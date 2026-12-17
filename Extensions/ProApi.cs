using System.Reflection;
using Avalonia.Controls;
using pxdAudioSwitcher.Services;
using pxdAudioSwitcher.Views;

namespace pxdAudioSwitcher.Extensions;

/// <summary>
/// An add-on that brings extra features. The public app has none; the Microsoft Store build ships
/// pxdAudioSwitcher.Pro.dll next to the exe, which is found and attached at start-up. Add-ons only add things:
/// everything in the public app works the same with or without one.
/// </summary>
public interface IProModule
{
    /// <summary>Called once at start-up, on the UI thread, after the switcher has started.</summary>
    void Attach(ProHost host);
}

/// <summary>"Start when I sign in" for the Store build (the package's StartupTask); the Run key doesn't work there.</summary>
public interface IStartupProvider
{
    Task<bool> IsEnabledAsync();
    Task<bool> SetAsync(bool enabled);
}

/// <summary>What an add-on can use: the switcher (devices, settings, hotkeys), and each settings window as it opens.</summary>
public sealed class ProHost
{
    internal ProHost(Switcher sw) => Switcher = sw;

    public Switcher Switcher { get; }
    public AppSettings Settings => Switcher.Settings;
    public string DataFolder => AppSettings.Folder;
    public bool IsPackaged => Platform.Packaged.IsPackaged;

    /// <summary>Raised on the UI thread each time the settings window is built (it is rebuilt every time it opens).</summary>
    public event Action<SettingsWindow>? WindowOpened;

    /// <summary>Raised when the tray menu is rebuilt: an add-on may add items (before Settings… / Quit).</summary>
    public event Action<NativeMenu>? TrayMenu;

    /// <summary>The Store build's "Start when I sign in".</summary>
    public IStartupProvider? Startup
    {
        get => Autostart.Packaged;
        set => Autostart.Packaged = value;
    }

    /// <summary>Opens the settings window.</summary>
    public Action OpenSettings { get; internal set; } = () => { };

    /// <summary>The window handle of the open settings window, or of nothing (for the Store purchase dialog).</summary>
    public Func<IntPtr> Hwnd { get; internal set; } = () => IntPtr.Zero;

    internal void Opened(SettingsWindow w) => WindowOpened?.Invoke(w);
    internal void Menu(NativeMenu m) => TrayMenu?.Invoke(m);
}

/// <summary>Finds pxdAudioSwitcher.Pro.dll next to the exe and attaches it. Never fails the app.</summary>
public static class ProLoader
{
    public const string FileName = "pxdAudioSwitcher.Pro.dll";

    public static List<IProModule> Loaded { get; } = new();
    public static string? Error { get; private set; }

    public static void Load(ProHost host, string? dir = null)
    {
        var path = Path.Combine(dir ?? AppContext.BaseDirectory, FileName);
        if (!File.Exists(path))
            return;
        try
        {
            var asm = Assembly.LoadFrom(path);
            foreach (var type in asm.GetExportedTypes().Where(t => typeof(IProModule).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false }))
            {
                var module = (IProModule)Activator.CreateInstance(type)!;
                module.Attach(host);
                Loaded.Add(module);
            }
        }
        catch (Exception ex)
        {
            Error = ex.Message;
        }
    }
}
