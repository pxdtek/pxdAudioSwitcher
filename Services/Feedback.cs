using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using pxdAudioSwitcher.Audio;
using pxdStandard;

namespace pxdAudioSwitcher.Services;

/// <summary>
/// "Send feedback" (Settings tab and the tray menu): the pxd App Standard window (pxdFeedback.cs), one at a time, with
/// this app's diagnostics: the devices it sees, the hotkey state and settings.json. Sent only if the person leaves
/// "Include diagnostic info" ticked, and they can read it first.
/// </summary>
public static class Feedback
{
    private static Window? _open;

    public static void Show(Window? owner, Switcher sw)
    {
        if (_open is not null)
        {
            if (_open.WindowState == WindowState.Minimized) _open.WindowState = WindowState.Normal;
            _open.Activate();
            return;
        }
        _open = pxdFeedback.Show(owner, "pxd Audio Switcher", BrandIcon.Render(36), () => Diagnostics(sw), AppIcon.Create(128));
        _open.Closed += (_, _) => _open = null;
    }

    public static string Diagnostics(Switcher sw)
    {
        var sb = new StringBuilder();
        foreach (var flow in new[] { EDataFlow.Render, EDataFlow.Capture })
        {
            var current = sw.Audio.GetDefault(flow);
            sb.AppendLine(flow == EDataFlow.Render ? "Playback devices:" : "Recording devices:");
            foreach (var d in sw.Audio.List(flow))
                sb.AppendLine($"  {(d.Id == current?.Id ? "*" : "-")} {d.FullName}");
        }
        sb.AppendLine($"Microphone muted: {sw.Audio.IsMicMuted()?.ToString() ?? "unknown"}");
        sb.AppendLine($"Hotkey problems: {(sw.HotkeyConflicts.Count == 0 ? "none" : string.Join("; ", sw.HotkeyConflicts))}");
        sb.AppendLine($"Session: {(OperatingSystem.IsLinux() ? Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "?" : "Windows")}");
        sb.AppendLine();
        sb.AppendLine("settings.json:");
        sb.AppendLine(JsonSerializer.Serialize(sw.Settings, new JsonSerializerOptions { WriteIndented = true }));
        return sb.ToString();
    }
}
