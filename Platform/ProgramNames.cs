using System.Diagnostics;
using System.Runtime.InteropServices;

namespace pxdAudioSwitcher.Platform;

/// <summary>
/// The name a profile lists a program by: "discord.exe" on Windows, "discord" or "firefox" on Linux. A Windows game run
/// through Wine or Proton keeps its Windows name ("wow.exe") on Linux too, so a profile can be shared between both.
/// </summary>
public static class ProgramNames
{
    /// <summary>Lower-case name of a running process, or null when it ended or isn't ours to look at.</summary>
    public static string? Of(int pid)
    {
        if (OperatingSystem.IsWindows())
            return ForegroundWatcher.ExeName((uint)pid);
        try
        {
            // Wine and Proton start a Windows program with its Windows path as argv[0]: "C:\Games\WoW\Wow.exe".
            var cmd = File.ReadAllText($"/proc/{pid}/cmdline");
            var argv0 = cmd.Split('\0')[0];
            if (argv0.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return argv0[(argv0.LastIndexOfAny(['\\', '/']) + 1)..].ToLowerInvariant();
            var exe = new FileInfo($"/proc/{pid}/exe").LinkTarget;
            if (!string.IsNullOrEmpty(exe))
                return Path.GetFileName(exe).ToLowerInvariant();
            return argv0.Length > 0 ? Path.GetFileName(argv0).ToLowerInvariant() : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Whether a listed name means the running one: "discord" matches "discord.exe" and the other way round.</summary>
    public static bool Same(string listed, string running) =>
        listed.Equals(running, StringComparison.OrdinalIgnoreCase)
        || Bare(listed).Equals(Bare(running), StringComparison.OrdinalIgnoreCase);

    private static string Bare(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;

    /// <summary>Whether a program a profile lists is running at all.</summary>
    public static bool IsRunning(string listed)
    {
        if (OperatingSystem.IsWindows())
        {
            var procs = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(listed));
            foreach (var p in procs)
                p.Dispose();
            return procs.Length > 0;
        }

        foreach (var dir in Directory.EnumerateDirectories("/proc"))
            if (int.TryParse(Path.GetFileName(dir), out var pid) && Of(pid) is { } name && Same(listed, name))
                return true;
        return false;
    }

    /// <summary>Names of the programs that have a window open, for the "add a program" lists.</summary>
    public static List<string> WithWindows()
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (OperatingSystem.IsWindows())
        {
            foreach (var proc in Process.GetProcesses())
            {
                using (proc)
                {
                    try
                    {
                        if (proc.MainWindowHandle != IntPtr.Zero && Of(proc.Id) is { } exe)
                            names.Add(exe);
                    }
                    catch
                    {
                        /* gone, or not ours to look at */
                    }
                }
            }
        }
        else
        {
            foreach (var pid in X11.WindowPids())
                if (Of(pid) is { } name)
                    names.Add(name);
        }

        names.Remove("pxdaudioswitcher.exe");
        names.Remove("pxdaudioswitcher");
        return names.ToList();
    }
}

/// <summary>
/// Linux side of <see cref="ForegroundWatcher"/>: the window manager writes the window in front into the root window's
/// _NET_ACTIVE_WINDOW property, and X11 tells whoever listens when it changes, so this sleeps until the focus moves.
/// </summary>
internal sealed class X11Foreground : IDisposable
{
    private readonly IntPtr _display;
    private readonly IntPtr _root;
    private readonly IntPtr _active;
    private readonly X11.EventLoop _loop;
    private readonly Action<string, int> _onForeground;
    private long _last;

    private X11Foreground(IntPtr display, Action<string, int> onForeground)
    {
        _display = display;
        _onForeground = onForeground;
        _root = X11.XDefaultRootWindow(display);
        _active = X11.XInternAtom(display, "_NET_ACTIVE_WINDOW", false);
        X11.XSelectInput(display, _root, X11.PropertyChangeMask);
        X11.XFlush(display);
        _loop = new X11.EventLoop(display, "pxd foreground", OnEvent);
    }

    public static X11Foreground? TryCreate(Action<string, int> onForeground)
    {
        var display = X11.Open();
        return display == IntPtr.Zero ? null : new X11Foreground(display, onForeground);
    }

    /// <summary>XPropertyEvent: atom at offset 40 (64-bit).</summary>
    private void OnEvent(IntPtr ev)
    {
        if (Marshal.ReadInt32(ev) != X11.PropertyNotify || Marshal.ReadIntPtr(ev, 40) != _active)
            return;
        var window = X11.Longs(_display, _root, "_NET_ACTIVE_WINDOW").FirstOrDefault();
        if (window == 0 || window == _last)
            return;
        _last = window;
        var pid = (int)X11.Longs(_display, (IntPtr)window, "_NET_WM_PID").FirstOrDefault();
        if (pid > 0 && ProgramNames.Of(pid) is { } name)
            X11.Post(() => _onForeground(name, pid));
    }

    public void Dispose()
    {
        _loop.Dispose();
        X11.XCloseDisplay(_display);
    }
}
