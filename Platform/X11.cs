using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace pxdAudioSwitcher.Platform;

/// <summary>
/// The few X11 (Xlib) calls the Linux side needs: global hotkeys (XGrabKey), the window in front (_NET_ACTIVE_WINDOW),
/// the programs that have windows (_NET_CLIENT_LIST) and the mouse position. Each user opens its own connection to the
/// X server, so nothing here shares Avalonia's. On a Wayland desktop these reach XWayland, which sees X11 windows only
/// (most games, Steam and Wine/Proton included); native Wayland windows are invisible to it.
/// </summary>
internal static class X11
{
    private const string Lib = "libX11.so.6";

    public const int KeyPress = 2, KeyRelease = 3, PropertyNotify = 28;
    public const long PropertyChangeMask = 1L << 22;
    public const uint ShiftMask = 1, LockMask = 2, ControlMask = 4, Mod1Mask = 8, Mod2Mask = 16, Mod4Mask = 64;

    private static readonly object InitLock = new();
    private static bool _threadsReady;

    /// <summary>Whether there is an X server to talk to ($DISPLAY set and libX11 installed).</summary>
    public static bool Available()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY")))
            return false;
        var d = Open();
        if (d == IntPtr.Zero)
            return false;
        XCloseDisplay(d);
        return true;
    }

    /// <summary>A desktop where X11 only reaches X11 windows: hotkeys and "program in front" are partial there.</summary>
    public static bool IsWayland =>
        !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
        || string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase);

    /// <summary>Opens a new connection; IntPtr.Zero when there is no X server or no libX11.</summary>
    public static IntPtr Open()
    {
        try
        {
            lock (InitLock)
            {
                if (!_threadsReady)
                {
                    XInitThreads();   // more than one thread uses Xlib (Avalonia's and ours); harmless if already done
                    _threadsReady = true;
                }
            }

            return XOpenDisplay(null);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            return IntPtr.Zero;
        }
    }

    // ---- Small shared connection for one-off questions from the UI thread ------------------------------------------

    private static readonly object QueryLock = new();
    private static IntPtr _query;

    private static T Query<T>(Func<IntPtr, T> ask, T none)
    {
        lock (QueryLock)
        {
            if (_query == IntPtr.Zero)
                _query = Open();
            return _query == IntPtr.Zero ? none : ask(_query);
        }
    }

    /// <summary>Where the mouse is, in screen pixels, or null without X11.</summary>
    public static (int X, int Y)? Pointer() => Query<(int, int)?>(d =>
        XQueryPointer(d, XDefaultRootWindow(d), out _, out _, out var x, out var y, out _, out _, out _) ? (x, y) : null, null);

    /// <summary>Process ids of every program that has a window on the desktop.</summary>
    public static List<int> WindowPids() => Query(d =>
    {
        var pids = new List<int>();
        foreach (var w in Longs(d, XDefaultRootWindow(d), "_NET_CLIENT_LIST"))
            if (Longs(d, (IntPtr)w, "_NET_WM_PID").FirstOrDefault() is var pid and > 0)
                pids.Add((int)pid);
        return pids;
    }, new List<int>());

    /// <summary>A window property made of 32-bit items (which Xlib hands back as longs), e.g. a window list or a pid.</summary>
    public static long[] Longs(IntPtr d, IntPtr window, string property)
    {
        var atom = XInternAtom(d, property, true);
        if (atom == IntPtr.Zero)
            return [];
        if (XGetWindowProperty(d, window, atom, 0, 4096, false, IntPtr.Zero, out _, out var format, out var count, out _, out var data) != 0
            || data == IntPtr.Zero)
            return [];
        try
        {
            if (format != 32)
                return [];
            var result = new long[(int)count];
            Marshal.Copy(data, result, 0, result.Length);
            return result;
        }
        finally
        {
            XFree(data);
        }
    }

    /// <summary>Runs <paramref name="action"/> on the UI thread, catching anything it throws.</summary>
    public static void Post(Action action) => Dispatcher.UIThread.Post(() =>
    {
        try
        {
            action();
        }
        catch
        {
            /* one failed switch must not take the app down */
        }
    });

    // ---- Waiting for events without polling ------------------------------------------------------------------------

    /// <summary>
    /// A thread that sleeps until the X connection has something to read (or <see cref="Wake"/> is called), then hands
    /// every waiting event to a handler. Nothing runs while nothing happens.
    /// </summary>
    public sealed class EventLoop : IDisposable
    {
        private readonly IntPtr _display;
        private readonly Action<IntPtr> _onEvent;
        private readonly int[] _wake = new int[2];
        private volatile bool _stop;
        private readonly Thread _thread;

        public EventLoop(IntPtr display, string name, Action<IntPtr> onEvent)
        {
            _display = display;
            _onEvent = onEvent;
            if (pipe(_wake) != 0)
                _wake[0] = _wake[1] = -1;
            _thread = new Thread(Run) { IsBackground = true, Name = name };
            _thread.Start();
        }

        private void Run()
        {
            var fds = new PollFd[] { new() { Fd = XConnectionNumber(_display), Events = 1 }, new() { Fd = _wake[0], Events = 1 } };
            var ev = Marshal.AllocHGlobal(256);   // XEvent is 192 bytes on 64-bit
            try
            {
                while (!_stop)
                {
                    XLockDisplay(_display);
                    try
                    {
                        while (!_stop && XPending(_display) > 0)
                        {
                            XNextEvent(_display, ev);
                            _onEvent(ev);
                        }
                    }
                    finally
                    {
                        XUnlockDisplay(_display);
                    }

                    if (_stop)
                        break;
                    fds[0].Revents = fds[1].Revents = 0;
                    poll(fds, _wake[0] >= 0 ? 2u : 1u, -1);
                    if ((fds[1].Revents & 1) != 0)
                        read(_wake[0], new byte[16], 16);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(ev);
            }
        }

        /// <summary>Wakes the thread so it reads events another thread's request may have left waiting.</summary>
        public void Wake()
        {
            if (_wake[1] >= 0)
                write(_wake[1], [1], 1);
        }

        public void Dispose()
        {
            _stop = true;
            Wake();
            _thread.Join(1000);
            if (_wake[0] >= 0)
            {
                close(_wake[0]);
                close(_wake[1]);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events, Revents;
    }

    [DllImport("libc", SetLastError = true)]
    private static extern int poll([In, Out] PollFd[] fds, uint count, int timeout);

    [DllImport("libc")]
    private static extern int pipe(int[] fds);

    [DllImport("libc")]
    private static extern nint read(int fd, byte[] buffer, nint count);

    [DllImport("libc")]
    private static extern nint write(int fd, byte[] buffer, nint count);

    [DllImport("libc")]
    private static extern int close(int fd);

    // ---- Xlib ------------------------------------------------------------------------------------------------------

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate int ErrorHandler(IntPtr display, IntPtr error);

    [DllImport(Lib)] public static extern int XInitThreads();
    [DllImport(Lib)] public static extern IntPtr XOpenDisplay(string? name);
    [DllImport(Lib)] public static extern int XCloseDisplay(IntPtr display);
    [DllImport(Lib)] public static extern IntPtr XDefaultRootWindow(IntPtr display);
    [DllImport(Lib)] public static extern int XConnectionNumber(IntPtr display);
    [DllImport(Lib)] public static extern IntPtr XInternAtom(IntPtr display, string name, bool onlyIfExists);
    [DllImport(Lib)] public static extern int XSelectInput(IntPtr display, IntPtr window, long mask);
    [DllImport(Lib)] public static extern int XPending(IntPtr display);
    [DllImport(Lib)] public static extern int XNextEvent(IntPtr display, IntPtr ev);
    [DllImport(Lib)] public static extern int XFlush(IntPtr display);
    [DllImport(Lib)] public static extern int XSync(IntPtr display, bool discard);
    [DllImport(Lib)] public static extern void XLockDisplay(IntPtr display);
    [DllImport(Lib)] public static extern void XUnlockDisplay(IntPtr display);
    [DllImport(Lib)] public static extern int XFree(IntPtr data);
    [DllImport(Lib)] public static extern byte XKeysymToKeycode(IntPtr display, IntPtr keysym);
    [DllImport(Lib)] public static extern int XGrabKey(IntPtr display, int keycode, uint modifiers, IntPtr window, bool ownerEvents, int pointerMode, int keyboardMode);
    [DllImport(Lib)] public static extern int XUngrabKey(IntPtr display, int keycode, uint modifiers, IntPtr window);
    [DllImport(Lib)] public static extern IntPtr XSetErrorHandler(IntPtr handler);
    [DllImport(Lib)] public static extern bool XkbSetDetectableAutoRepeat(IntPtr display, bool detectable, IntPtr supported);

    [DllImport(Lib)]
    public static extern int XGetWindowProperty(IntPtr display, IntPtr window, IntPtr property, long offset, long length, bool delete,
        IntPtr reqType, out IntPtr actualType, out int actualFormat, out ulong count, out ulong bytesAfter, out IntPtr data);

    [DllImport(Lib)]
    private static extern bool XQueryPointer(IntPtr display, IntPtr window, out IntPtr root, out IntPtr child,
        out int rootX, out int rootY, out int winX, out int winY, out uint mask);
}
