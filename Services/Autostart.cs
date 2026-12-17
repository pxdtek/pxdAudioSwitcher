using Microsoft.Win32;

namespace pxdAudioSwitcher.Services;

/// <summary>
/// Start at sign-in: a per-user Run registry entry on Windows, an XDG autostart entry
/// (~/.config/autostart/pxdAudioSwitcher.desktop) on Linux, which GNOME, KDE, Xfce, Cinnamon and others all read.
/// In the Store build it's the package's StartupTask instead (the Pro add-on, which every Store copy ships, provides
/// that: <see cref="Packaged"/>).
/// </summary>
public static class Autostart
{
    /// <summary>The Store build's StartupTask; null in the zip build.</summary>
    public static Extensions.IStartupProvider? Packaged { get; set; }

    /// <summary>"Start when I sign in" can be offered (always, except a Store build without its provider).</summary>
    public static bool Available => !Platform.Packaged.IsPackaged || Packaged is not null;

    private const string AppName = "pxdAudioSwitcher";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The autostart entry; $XDG_CONFIG_HOME is honoured, as the spec asks.</summary>
    internal static string DesktopFile =>
        Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } config
            ? config
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "autostart", AppName + ".desktop");

    public static bool IsEnabled()
    {
        if (Platform.Packaged.IsPackaged)
            return _packagedOn;
        if (!OperatingSystem.IsWindows())
            return LaunchCommand() is { } cmd && File.Exists(DesktopFile)
                   && File.ReadAllLines(DesktopFile).Contains("Exec=" + cmd + " --minimized");
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return LaunchCommand() is { } command && key?.GetValue(AppName) is string existing
                   && string.Equals(existing, command + " --minimized", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static bool _packagedOn;

    /// <summary>Asks the StartupTask (Store build) for its state; the zip build answers at once.</summary>
    public static async Task<bool> IsEnabledAsync()
    {
        if (Packaged is null)
            return IsEnabled();
        _packagedOn = await Packaged.IsEnabledAsync();
        return _packagedOn;
    }

    public static void Set(bool enabled)
    {
        if (Platform.Packaged.IsPackaged)
        {
            if (Packaged is { } p)
                _ = p.SetAsync(enabled).ContinueWith(t => _packagedOn = t.IsCompletedSuccessfully && t.Result, TaskScheduler.Default);
            return;
        }

        var command = LaunchCommand() ?? throw new InvalidOperationException("Can't determine how this app was launched.");
        if (!OperatingSystem.IsWindows())
        {
            if (!enabled)
            {
                File.Delete(DesktopFile);
                return;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(DesktopFile)!);
            File.WriteAllText(DesktopFile, string.Join("\n",
                "[Desktop Entry]",
                "Type=Application",
                "Name=pxd Audio Switcher",
                "Comment=Switch speakers, headset and microphone with one key",
                "Exec=" + command + " --minimized",
                "Icon=" + InstallIcon(),
                "Terminal=false",
                "X-GNOME-Autostart-enabled=true",
                "") );
            return;
        }

        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
            key.SetValue(AppName, command + " --minimized");
        else
            key.DeleteValue(AppName, throwOnMissingValue: false);
    }

    /// <summary>
    /// Puts the app's own icon in the user's icon theme and returns its name, so the entry doesn't show a generic sound
    /// card; falls back to that one if the file can't be written.
    /// </summary>
    private static string InstallIcon()
    {
        try
        {
            var data = Environment.GetEnvironmentVariable("XDG_DATA_HOME") is { Length: > 0 } dir
                ? dir
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
            var png = Path.Combine(data, "icons", "hicolor", "256x256", "apps", AppName + ".png");
            Directory.CreateDirectory(Path.GetDirectoryName(png)!);
            BrandIcon.Write(png);
            return AppName;
        }
        catch
        {
            return "audio-card";
        }
    }

    private static string? LaunchCommand()
    {
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(exe))
            return null;

        // Running through "dotnet pxdAudioSwitcher.dll" (e.g. dotnet run): register the dll under dotnet instead.
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var dll = Environment.GetCommandLineArgs().FirstOrDefault();
            return string.IsNullOrEmpty(dll) ? null : $"\"{exe}\" \"{dll}\"";
        }

        return $"\"{exe}\"";
    }
}
