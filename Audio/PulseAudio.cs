using System.Diagnostics;

namespace pxdAudioSwitcher.Audio;

/// <summary>
/// Linux audio through <c>pactl</c>, which talks to PulseAudio and to PipeWire (through pipewire-pulse, the default on
/// current Ubuntu, Fedora, Mint, Arch and SteamOS) the same way. A device id is the sink or source name, e.g.
/// "alsa_output.pci-0000_00_1f.3.analog-stereo", which stays the same across restarts.
/// </summary>
internal sealed class PulseAudio : IDisposable
{
    /// <summary>One sink or source as <c>pactl list</c> shows it.</summary>
    internal sealed record Node(int Index, string Name, string Description, bool Muted, bool Monitor, bool Unplugged);

    private Process? _subscribe;

    /// <summary>Raised (on a background thread) when a device comes or goes, or the default changes.</summary>
    public event Action? Changed;

    public PulseAudio(bool watch)
    {
        if (watch)
            Watch();
    }

    /// <summary>Whether <c>pactl</c> is installed and reaches a sound server.</summary>
    public static bool Available() => Run("info") is not null;

    public List<AudioDevice> List(EDataFlow flow) =>
        Nodes(flow).Where(n => !n.Monitor && !n.Unplugged).Select(n => ToDevice(n, flow)).ToList();

    public AudioDevice? GetDefault(EDataFlow flow)
    {
        var name = DefaultName(flow);
        return name is null ? null : Nodes(flow).FirstOrDefault(n => n.Name == name) is { } n ? ToDevice(n, flow) : null;
    }

    public bool SetDefault(string id, EDataFlow flow) =>
        Run(flow == EDataFlow.Render ? "set-default-sink" : "set-default-source", id) is not null;

    public bool? SetMicMute(bool? mute)
    {
        if (DefaultName(EDataFlow.Capture) is not { } mic)
            return null;
        var target = mute ?? !(IsMuted(mic) ?? false);
        return Run("set-source-mute", mic, target ? "1" : "0") is null ? null : target;
    }

    public bool? IsMicMuted() => DefaultName(EDataFlow.Capture) is { } mic ? IsMuted(mic) : null;

    private bool? IsMuted(string source) => Nodes(EDataFlow.Capture).FirstOrDefault(n => n.Name == source)?.Muted;

    /// <summary>
    /// Moves every playing stream (or, for recording, every stream recording from a microphone) that isn't on
    /// <paramref name="id"/> there. PulseAudio leaves running streams where they are when the default changes, and
    /// PipeWire does the same for streams that were given a device of their own, so this is what makes them follow.
    /// Returns how many were moved.
    /// </summary>
    public int MoveStreams(string id, EDataFlow flow)
    {
        var nodes = Nodes(flow);
        if (nodes.FirstOrDefault(n => n.Name == id) is not { } target)
            return 0;
        // A stream recording from a monitor (a visualizer, a recorder of what's playing) is not using a microphone.
        var movable = nodes.Where(n => n.Index != target.Index && !n.Monitor).Select(n => n.Index).ToHashSet();
        var render = flow == EDataFlow.Render;
        var moved = 0;
        foreach (var line in (Run("list", "short", render ? "sink-inputs" : "source-outputs") ?? "").Split('\n'))
        {
            var cols = line.Split('\t');
            if (cols.Length < 2 || !int.TryParse(cols[0], out var stream) || !int.TryParse(cols[1], out var on) || !movable.Contains(on))
                continue;
            if (Run(render ? "move-sink-input" : "move-source-output", stream.ToString(), id) is not null)
                moved++;
        }

        return moved;
    }

    private static AudioDevice ToDevice(Node n, EDataFlow flow) => new(n.Name, n.Description.Length > 0 ? n.Description : n.Name, "", flow);

    private static string? DefaultName(EDataFlow flow)
    {
        var key = flow == EDataFlow.Render ? "Default Sink: " : "Default Source: ";
        var line = (Run("info") ?? "").Split('\n').FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal));
        var name = line?[key.Length..].Trim();
        return string.IsNullOrEmpty(name) || name == "@DEFAULT_SINK@" ? null : name;
    }

    /// <summary>Every sink or source, parsed from <c>pactl list sinks|sources</c> (run in the C locale, so in English).</summary>
    internal static List<Node> Nodes(EDataFlow flow) => Parse(Run("list", flow == EDataFlow.Render ? "sinks" : "sources") ?? "");

    internal static List<Node> Parse(string text)
    {
        var result = new List<Node>();
        int index = -1;
        string name = "", description = "", activePort = "";
        bool muted = false, monitor = false, inPorts = false;
        var unavailablePorts = new HashSet<string>();

        void Flush()
        {
            if (index >= 0 && name.Length > 0)
                result.Add(new Node(index, name, description, muted, monitor, activePort.Length > 0 && unavailablePorts.Contains(activePort)));
            index = -1;
            name = description = activePort = "";
            muted = monitor = inPorts = false;
            unavailablePorts.Clear();
        }

        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("Sink #", StringComparison.Ordinal) || line.StartsWith("Source #", StringComparison.Ordinal))
            {
                Flush();
                _ = int.TryParse(line[(line.IndexOf('#') + 1)..].Trim(), out index);
                continue;
            }

            var depth = line.Length - line.TrimStart('\t').Length;
            var body = line.Trim();
            if (depth == 1)
            {
                inPorts = body == "Ports:";
                if (Value(body, "Name:") is { } n) name = n;
                else if (Value(body, "Description:") is { } d) description = d;
                else if (Value(body, "Mute:") is { } m) muted = m == "yes";
                else if (Value(body, "Monitor of Sink:") is { } of) monitor |= of != "n/a";
                else if (Value(body, "Active Port:") is { } p) activePort = p;
            }
            else if (depth == 2 && inPorts)
            {
                // "analog-output-headphones: Headphones (type: Headphones, priority: 9900, not available)"
                var colon = body.IndexOf(':');
                if (colon > 0 && body.EndsWith("not available)", StringComparison.Ordinal))
                    unavailablePorts.Add(body[..colon]);
            }
            else if (depth == 2 && body.StartsWith("device.class = \"monitor\"", StringComparison.Ordinal))
                monitor = true;
        }

        Flush();
        return result;

        static string? Value(string body, string key) =>
            body.StartsWith(key, StringComparison.Ordinal) ? body[key.Length..].Trim() : null;
    }

    /// <summary>
    /// <c>pactl subscribe</c> prints one line per event. Volume changes ("change" on a sink) come constantly and are
    /// ignored, as on Windows; a device coming or going, or a new default ("change" on server), counts.
    /// </summary>
    private void Watch()
    {
        try
        {
            _subscribe = Process.Start(Start("subscribe"));
            if (_subscribe is null)
                return;
            _subscribe.OutputDataReceived += (_, e) =>
            {
                var line = e.Data ?? "";
                var device = line.Contains(" on sink #", StringComparison.Ordinal) || line.Contains(" on source #", StringComparison.Ordinal)
                             || line.Contains(" on card #", StringComparison.Ordinal);
                if ((device && (line.StartsWith("Event 'new'", StringComparison.Ordinal) || line.StartsWith("Event 'remove'", StringComparison.Ordinal)))
                    || line.StartsWith("Event 'change' on server", StringComparison.Ordinal)
                    || line.StartsWith("Event 'change' on card", StringComparison.Ordinal))   // a headphone jack plugged in
                    Changed?.Invoke();
            };
            _subscribe.BeginOutputReadLine();
        }
        catch
        {
            _subscribe = null;   // no pactl: the lists just don't refresh by themselves
        }
    }

    private static ProcessStartInfo Start(params string[] args)
    {
        var psi = new ProcessStartInfo("pactl")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var a in args)
            psi.ArgumentList.Add(a);
        psi.Environment["LC_ALL"] = "C";   // English field names whatever the desktop language
        return psi;
    }

    /// <summary>Runs pactl and returns what it printed, or null when it failed or isn't installed.</summary>
    internal static string? Run(params string[] args)
    {
        try
        {
            using var p = Process.Start(Start(args));
            if (p is null)
                return null;
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(3000))
            {
                p.Kill();
                return null;
            }

            return p.ExitCode == 0 ? output.GetAwaiter().GetResult() : null;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        try
        {
            _subscribe?.Kill();
        }
        catch
        {
            /* already gone */
        }

        _subscribe?.Dispose();
        _subscribe = null;
    }
}
