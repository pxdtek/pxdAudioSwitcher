using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using pxdAudioSwitcher.Audio;
using pxdAudioSwitcher.Platform;
using pxdAudioSwitcher.Services;
using pxdStandard;

namespace pxdAudioSwitcher.Views;

/// <summary>
/// First start: the speakers and headsets as big cards (use one now, hear it, tick which ones the hotkey goes
/// through), the hotkeys in large print, and where the app lives afterwards (the tray).
/// </summary>
public sealed class WelcomeWindow : Window
{
    private readonly Switcher _sw;
    private readonly StackPanel _cards = new() { Spacing = 8 };

    private AppSettings S => _sw.Settings;

    public WelcomeWindow(Switcher sw)
    {
        _sw = sw;
        Title = "Welcome to pxd Audio Switcher";
        Width = 600;
        Height = 720;
        MinWidth = 480;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = AppIcon.Create(128);

        var keys = new WrapPanel { Orientation = Orientation.Horizontal };
        void Key(Hotkey? k, string what)
        {
            if (k is null)
                return;
            keys.Children.Add(new Border
            {
                Classes = { "card" }, Padding = new Thickness(12, 8), Margin = new Thickness(0, 0, 8, 8),
                Child = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = k.ToString(), FontSize = 18, FontWeight = FontWeight.Bold, Classes = { "neon" } },
                        new TextBlock { Text = what, Classes = { "muted" }, FontSize = 12 },
                    },
                },
            });
        }

        Key(S.PlaybackHotkey, "next speaker or headset");
        Key(S.RecordingHotkey, "next microphone");
        Key(S.MuteHotkey, "mute the microphone");

        var done = new Button { Classes = { "primary" }, Content = "Done", MinWidth = 120, HorizontalAlignment = HorizontalAlignment.Right };
        done.Click += (_, _) => Close();
        var body = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 14, Margin = new Thickness(22, 12, 30, 18),
                Children =
                {
                    new TextBlock { Text = "Switch your sound with one key", FontSize = 22, FontWeight = FontWeight.Bold, Classes = { "neon" } },
                    new TextBlock { Text = "Your speakers and headsets. Use one now, or tick the ones the hotkey moves between.", Classes = { "muted" }, TextWrapping = TextWrapping.Wrap },
                    _cards,
                    new TextBlock { Text = "HOTKEYS (work everywhere, even in games)", Classes = { "label" }, Margin = new Thickness(0, 6, 0, 0) },
                    keys,
                    new Border
                    {
                        Classes = { "card" }, Padding = new Thickness(14), Background = new SolidColorBrush(Color.Parse("#0C2230")), BorderBrush = new SolidColorBrush(Color.Parse("#1E5A7A")),
                        Child = new StackPanel
                        {
                            Spacing = 4,
                            Children =
                            {
                                new TextBlock { Text = "It keeps running in the tray", FontWeight = FontWeight.SemiBold },
                                new TextBlock
                                {
                                    Text = "Look for the speaker icon by the clock (click the ↑ arrow if it's hidden). Left-click it to switch; right-click for profiles and settings.",
                                    Classes = { "muted" }, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                                },
                            },
                        },
                    },
                    done,
                },
            },
        };
        Content = pxdChrome.Wrap(this, body, "pxd Audio Switcher", BrandIcon.Render(36), resizable: true);
        Build();
        _sw.DevicesChanged += Build;
        Closed += (_, _) =>
        {
            _sw.DevicesChanged -= Build;
            S.WelcomeSeen = true;
            S.Save();
        };
    }

    private void Build()
    {
        _cards.Children.Clear();
        var current = _sw.Audio.GetDefault(EDataFlow.Render)?.Id;
        var devices = _sw.Audio.List(EDataFlow.Render);
        if (devices.Count == 0)
            _cards.Children.Add(new TextBlock { Text = "No speakers or headsets are plugged in right now.", Classes = { "muted" } });
        foreach (var d in devices)
        {
            var device = d;
            var inUse = d.Id == current;
            var tick = new CheckBox { Content = "In the hotkey cycle", IsChecked = S.PlaybackCycle.Count == 0 || S.PlaybackCycle.Contains(d.Id), FontSize = 12 };
            tick.IsCheckedChanged += (_, _) =>
            {
                var all = _sw.Audio.List(EDataFlow.Render).Select(x => x.Id).ToList();
                var cycle = S.PlaybackCycle.Count == 0 ? new List<string>(all) : new List<string>(S.PlaybackCycle);
                if (tick.IsChecked == true && !cycle.Contains(device.Id))
                    cycle.Add(device.Id);
                else if (tick.IsChecked != true)
                    cycle.Remove(device.Id);
                S.PlaybackCycle = all.All(cycle.Contains) ? new List<string>() : cycle;
                S.Save();
            };
            Control action;
            if (inUse)
            {
                var test = new Button { Content = "▶  Test sound", MinHeight = 34 };
                test.Click += (_, _) => Banner.Chime();
                action = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { new TextBlock { Text = "IN USE", FontWeight = FontWeight.Bold, FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#19F58C")), VerticalAlignment = VerticalAlignment.Center }, test },
                };
            }
            else
            {
                var use = new Button { Classes = { "primary" }, Content = "Use now", MinHeight = 34 };
                use.Click += (_, _) =>
                {
                    if (_sw.SwitchTo(device))
                        Banner.Chime();
                    Build();
                };
                action = use;
            }

            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 14 };
            grid.Children.Add(new Border
            {
                Width = 44, Height = 44, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center,
                Background = new SolidColorBrush(Color.Parse(inUse ? "#0C2A1D" : "#1D212C")),
                Child = new Viewbox
                {
                    Margin = new Thickness(10),
                    Child = new Grid
                    {
                        Width = 100, Height = 100,
                        Children =
                        {
                            new Avalonia.Controls.Shapes.Path { Data = AppIcon.Speaker, Fill = new SolidColorBrush(Color.Parse(inUse ? "#19F58C" : "#8A92A6")) },
                            new Avalonia.Controls.Shapes.Path { Data = AppIcon.Waves, Stroke = new SolidColorBrush(Color.Parse(inUse ? "#19F58C" : "#8A92A6")), StrokeThickness = 10, StrokeLineCap = PenLineCap.Round },
                        },
                    },
                },
            });
            var names = new StackPanel
            {
                Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = d.Name, FontSize = 16, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = d.Adapter, Classes = { "muted" }, FontSize = 11, IsVisible = d.Adapter.Length > 0, TextTrimming = TextTrimming.CharacterEllipsis },
                    tick,
                },
            };
            Grid.SetColumn(names, 1);
            grid.Children.Add(names);
            Grid.SetColumn(action, 2);
            action.VerticalAlignment = VerticalAlignment.Center;
            grid.Children.Add(action);
            var card = new Border { Classes = { "card" }, Padding = new Thickness(14, 10), Child = grid };
            if (inUse)
                card.BorderBrush = new SolidColorBrush(Color.Parse("#1D5A47"));
            _cards.Children.Add(card);
        }
    }
}
