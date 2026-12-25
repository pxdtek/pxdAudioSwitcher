using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pxdAudioSwitcher.Audio;
using pxdAudioSwitcher.Services;

namespace pxdAudioSwitcher.Views;

/// <summary>
/// A small device list that opens at the mouse (left-click on the tray icon): click a speaker or microphone to use it.
/// Closes when it loses focus, after a pick, or with Esc. Arrow keys and Enter work too.
/// </summary>
public sealed class QuickMenu : Window
{
    private static QuickMenu? _open;
    private readonly Switcher _sw;
    private readonly Action _openSettings;
    private readonly List<Button> _items = new();

    private QuickMenu(Switcher sw, Action openSettings)
    {
        _sw = sw;
        _openSettings = openSettings;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowDecorations = WindowDecorations.None;
        Topmost = true;
        ShowInTaskbar = false;
        CanResize = false;
        Background = Brushes.Transparent;
        TransparencyLevelHint = new[] { WindowTransparencyLevel.Transparent };
        Content = new Border { Padding = new Thickness(10), Child = Build() };
        Deactivated += (_, _) => Close();
        Closed += (_, _) => _open = null;
        KeyDown += (_, e) =>
        {
            if (e.Key == Avalonia.Input.Key.Escape)
                Close();
            else if (e.Key is Avalonia.Input.Key.Down or Avalonia.Input.Key.Up && _items.Count > 0)
            {
                var at = _items.FindIndex(b => b.IsFocused);
                var next = at < 0 ? 0 : (at + (e.Key == Avalonia.Input.Key.Down ? 1 : _items.Count - 1)) % _items.Count;
                _items[next].Focus();
                e.Handled = true;
            }
        };
    }

    /// <summary>Opens the list at the mouse (or closes it if it's open).</summary>
    public static void Toggle(Switcher sw, Action openSettings)
    {
        if (_open is not null)
        {
            _open.Close();
            return;
        }

        _open = new QuickMenu(sw, openSettings);
        _open.Opened += (_, _) => _open?.PlaceAtMouse();
        _open.Show();
        _open.Activate();
        _open._items.FirstOrDefault(b => b.Tag is true)?.Focus();
    }

    /// <summary>The list itself (also drawn by the self-test).</summary>
    public static Control Preview(Switcher sw) => new QuickMenu(sw, () => { }).Build();

    private Control Build()
    {
        var p = new StackPanel { Spacing = 2, MinWidth = 280 };
        Section(p, "PLAYBACK", EDataFlow.Render);
        Section(p, "MICROPHONE", EDataFlow.Capture);
        var more = new Button { Classes = { "ghost" }, Content = "Settings…", HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, MinHeight = 30, Padding = new Thickness(10, 4), Margin = new Thickness(0, 6, 0, 0) };
        more.Click += (_, _) =>
        {
            Close();
            _openSettings();
        };
        p.Children.Add(more);
        return new Border
        {
            Background = new SolidColorBrush(Color.Parse("#F7161922")), BorderBrush = new SolidColorBrush(Color.Parse("#1D5A47")), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(8), BoxShadow = BoxShadows.Parse("0 8 28 0 #88000000"), Child = p,
        };
    }

    private void Section(StackPanel p, string title, EDataFlow flow)
    {
        p.Children.Add(new TextBlock { Text = title, Classes = { "label" }, Margin = new Thickness(10, p.Children.Count == 0 ? 2 : 10, 0, 4) });
        var current = _sw.Audio.GetDefault(flow)?.Id;
        var devices = _sw.Audio.List(flow);
        if (devices.Count == 0)
            p.Children.Add(new TextBlock { Text = "Nothing plugged in", Classes = { "muted" }, Margin = new Thickness(10, 0, 0, 4) });
        foreach (var d in devices)
        {
            var device = d;
            var inUse = d.Id == current;
            var dot = new Border
            {
                Width = 10, Height = 10, CornerRadius = new CornerRadius(5), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.Parse(inUse ? "#19F58C" : "#00000000")),
                BorderBrush = new SolidColorBrush(Color.Parse(inUse ? "#19F58C" : "#5A6378")), BorderThickness = new Thickness(1.5),
            };
            var b = new Button
            {
                Classes = { "ghost" }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left,
                MinHeight = 34, Padding = new Thickness(10, 4), Tag = inUse,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10,
                    Children =
                    {
                        dot,
                        new StackPanel
                        {
                            Children =
                            {
                                new TextBlock { Text = d.Name, FontWeight = inUse ? FontWeight.SemiBold : FontWeight.Normal, Foreground = new SolidColorBrush(Color.Parse("#E8EAF0")) },
                                new TextBlock { Text = d.Adapter, Classes = { "muted" }, FontSize = 11, IsVisible = d.Adapter.Length > 0 },
                            },
                        },
                    },
                },
            };
            b.Click += (_, _) =>
            {
                _sw.SwitchTo(device);
                Close();
            };
            _items.Add(b);
            p.Children.Add(b);
        }
    }

    /// <summary>Just above (or below) the mouse, kept inside the screen's working area.</summary>
    private void PlaceAtMouse()
    {
        GetCursorPos(out var c);
        var screen = Screens.ScreenFromPoint(new PixelPoint(c.X, c.Y)) ?? Screens.Primary;
        if (screen is null)
            return;
        var scale = screen.Scaling;
        var w = (int)(Bounds.Width * scale);
        var h = (int)(Bounds.Height * scale);
        var area = screen.WorkingArea;
        var x = Math.Clamp(c.X - w / 2, area.X, Math.Max(area.X, area.Right - w));
        var y = c.Y - h > area.Y ? c.Y - h : c.Y;
        y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - h));
        Position = new PixelPoint(x, y);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Pt { public int X, Y; }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Pt point);
}
