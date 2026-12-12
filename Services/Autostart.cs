using Microsoft.Win32;

namespace pxdAudioSwitcher.Services;

/// <summary>
/// Start at sign-in: a per-user Run registry entry on Windows, an XDG autostart entry
/// (~/.config/autostart/pxdAudioSwitcher.desktop) on Linux, which GNOME, KDE, Xfce, Cinnamon and others all read.
/// </summary>
public static class Autostart
{
    private const string AppName = "pxdAudioSwitcher";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>The autostart entry; $XDG_CONFIG_HOME is honoured, as the spec asks.</summary>
    internal static string DesktopFile =>
        Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME") is { Length: > 0 } config
            ? config
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "autostart", AppName + ".desktop");

    public static bool IsEnabled()
    {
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

    public static void Set(bool enabled)
    {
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
                "Icon=audio-card",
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
