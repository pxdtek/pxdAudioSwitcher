using System.Runtime.InteropServices;

namespace pxdAudioSwitcher.Platform;

/// <summary>The hotkey side the switcher talks to: <see cref="HotkeyManager"/> on Windows, X11 grabs on Linux.</summary>
public interface IHotkeys : IDisposable
{
    /// <summary>Registers a hotkey. Returns false when another program already owns that combination.</summary>
    bool Register(Hotkey key, Action action);

    void UnregisterAll();
}

/// <summary>
/// Linux hotkeys: XGrabKey on the root window, through a connection of our own with a thread that sleeps until a key
/// arrives. Each combination is grabbed four times (with and without Num Lock and Caps Lock), because X11 counts those as
/// modifiers too. A combination another program grabbed first fails with BadAccess, which is reported as a clash.
/// </summary>
internal sealed class X11Hotkeys : IHotkeys
{
    private static readonly uint[] LockVariants = [0, X11.Mod2Mask, X11.LockMask, X11.Mod2Mask | X11.LockMask];
    private const uint Relevant = X11.ShiftMask | X11.ControlMask | X11.Mod1Mask | X11.Mod4Mask;

    private readonly IntPtr _display;
    private readonly IntPtr _root;
    private readonly X11.EventLoop _loop;
    private readonly Dictionary<(int Code, uint Mods), Action> _actions = new();
    private readonly HashSet<int> _held = new();   // keycodes pressed and not yet released: auto-repeat doesn't re-fire

    // Xlib has one error handler per process; ours notes errors on our connection and hands the rest on (Avalonia's).
    private static X11.ErrorHandler? _handler;
    private static IntPtr _previous;
    private static IntPtr _watched;
    private static volatile bool _failed;
    private static readonly object GrabLock = new();

    private X11Hotkeys(IntPtr display)
    {
        _display = display;
        _root = X11.XDefaultRootWindow(display);
        X11.XkbSetDetectableAutoRepeat(display, true, IntPtr.Zero);
        _loop = new X11.EventLoop(display, "pxd hotkeys", OnEvent);
    }

    /// <summary>A hotkey manager on this desktop's X server, or null when there is none.</summary>
    public static X11Hotkeys? TryCreate()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            return null;
        var display = X11.Open();
        return display == IntPtr.Zero ? null : new X11Hotkeys(display);
    }

    public bool Register(Hotkey key, Action action)
    {
        var sym = Keysym(key.Vk);
        if (sym == 0)
            return false;
        var mods = Mods(key.Mods);
        bool ok;
        X11.XLockDisplay(_display);
        try
        {
            var code = X11.XKeysymToKeycode(_display, (IntPtr)sym);
            if (code == 0)
                return false;   // this keyboard has no such key
            ok = Grab(code, mods);
            if (ok)
                _actions[(code, mods)] = action;
        }
        finally
        {
            X11.XUnlockDisplay(_display);
        }

        _loop.Wake();
        return ok;
    }

    private bool Grab(int code, uint mods)
    {
        lock (GrabLock)
        {
            if (_handler is null)
            {
                _handler = OnError;
                _previous = X11.XSetErrorHandler(Marshal.GetFunctionPointerForDelegate(_handler));
            }

            _watched = _display;
            _failed = false;
            foreach (var extra in LockVariants)
                X11.XGrabKey(_display, code, mods | extra, _root, false, 1, 1);   // GrabModeAsync for both
            X11.XSync(_display, false);
            if (!_failed)
                return true;
            foreach (var extra in LockVariants)
                X11.XUngrabKey(_display, code, mods | extra, _root);
            X11.XSync(_display, false);
            return false;
        }
    }

    private static int OnError(IntPtr display, IntPtr error)
    {
        if (display == _watched)
        {
            _failed = true;   // BadAccess: someone else holds this combination
            return 0;
        }

        return _previous == IntPtr.Zero ? 0 : Marshal.GetDelegateForFunctionPointer<X11.ErrorHandler>(_previous)(display, error);
    }

    public void UnregisterAll()
    {
        X11.XLockDisplay(_display);
        try
        {
            foreach (var (code, mods) in _actions.Keys)
                foreach (var extra in LockVariants)
                    X11.XUngrabKey(_display, code, mods | extra, _root);
            X11.XFlush(_display);
            _actions.Clear();
            _held.Clear();
        }
        finally
        {
            X11.XUnlockDisplay(_display);
        }
    }

    /// <summary>On the hotkey thread, with the display locked. XKeyEvent: state at offset 80, keycode at 84 (64-bit).</summary>
    private void OnEvent(IntPtr ev)
    {
        var type = Marshal.ReadInt32(ev);
        if (type is not (X11.KeyPress or X11.KeyRelease))
            return;
        var state = (uint)Marshal.ReadInt32(ev, 80) & Relevant;
        var code = Marshal.ReadInt32(ev, 84);
        if (type == X11.KeyRelease)
        {
            _held.Remove(code);
            return;
        }

        if (!_held.Add(code))
            return;   // held down: the auto-repeat of a hotkey that already fired
        if (_actions.TryGetValue((code, state), out var action))
            X11.Post(action);
    }

    private static uint Mods(int mods) =>
        ((mods & Hotkey.Ctrl) != 0 ? X11.ControlMask : 0) | ((mods & Hotkey.Alt) != 0 ? X11.Mod1Mask : 0)
        | ((mods & Hotkey.Shift) != 0 ? X11.ShiftMask : 0) | ((mods & Hotkey.Win) != 0 ? X11.Mod4Mask : 0);

    /// <summary>The X11 keysym for a Windows virtual-key code (the settings keep hotkeys as Windows codes on every system).</summary>
    internal static long Keysym(int vk) => vk switch
    {
        >= 0x41 and <= 0x5A => 0x61 + (vk - 0x41),        // a…z
        >= 0x30 and <= 0x39 => vk,                         // 0…9
        >= 0x60 and <= 0x69 => 0xFFB0 + (vk - 0x60),       // KP_0…KP_9
        >= 0x70 and <= 0x87 => 0xFFBE + (vk - 0x70),       // F1…F24
        0x20 => 0x20, 0x21 => 0xFF55, 0x22 => 0xFF56, 0x23 => 0xFF57, 0x24 => 0xFF50,
        0x25 => 0xFF51, 0x26 => 0xFF52, 0x27 => 0xFF53, 0x28 => 0xFF54, 0x2D => 0xFF63, 0x2E => 0xFFFF,
        0x13 => 0xFF13, 0x91 => 0xFF14, 0x0D => 0xFF0D, 0x09 => 0xFF09,
        0x6A => 0xFFAA, 0x6B => 0xFFAB, 0x6D => 0xFFAD, 0x6E => 0xFFAE, 0x6F => 0xFFAF,
        0xAD => 0x1008FF12, 0xAE => 0x1008FF11, 0xAF => 0x1008FF13,
        0xB0 => 0x1008FF17, 0xB1 => 0x1008FF16, 0xB2 => 0x1008FF15, 0xB3 => 0x1008FF14,
        0xBA => 0x3B, 0xBB => 0x3D, 0xBC => 0x2C, 0xBD => 0x2D, 0xBE => 0x2E, 0xBF => 0x2F, 0xC0 => 0x60,
        0xDB => 0x5B, 0xDC => 0x5C, 0xDD => 0x5D, 0xDE => 0x27,
        _ => 0,
    };

    public void Dispose()
    {
        UnregisterAll();
        _loop.Dispose();
        X11.XCloseDisplay(_display);
    }
}

/// <summary>No X server at all (a Wayland-only session without XWayland): hotkeys come from the desktop's own shortcuts.</summary>
internal sealed class NoHotkeys : IHotkeys
{
    public bool Register(Hotkey key, Action action) => true;
    public void UnregisterAll() { }
    public void Dispose() { }
}
