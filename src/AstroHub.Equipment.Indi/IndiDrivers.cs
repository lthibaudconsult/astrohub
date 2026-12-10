// Licensed under the Mozilla Public License 2.0.
using System.Diagnostics;
using System.Xml.Linq;

namespace AstroHub.Equipment.Indi;

/// <summary>An INDI driver as listed in /usr/share/indi/*.xml.</summary>
public sealed record IndiDriverInfo(string Executable, string Label, string Manufacturer, string Group, string? Version, bool Installed)
{
    /// <summary>Which roles this driver can typically serve (used to pre-filter the UI lists).</summary>
    public IReadOnlyList<DeviceRole> Roles => Group switch
    {
        "CCDs" => DeviceRoles.Cameras.Concat(new[] { DeviceRole.FilterWheel }).ToArray(),
        "Telescopes" => new[] { DeviceRole.Mount },
        "Focusers" => new[] { DeviceRole.Focuser },
        "Filter Wheels" => new[] { DeviceRole.FilterWheel },
        "Auxiliary" => new[] { DeviceRole.FlatPanel },
        _ => Array.Empty<DeviceRole>(),
    };
}

public static class IndiDriverCatalog
{
    public const string DefaultFolder = "/usr/share/indi";

    /// <summary>Simulators that ship with INDI; also used when no driver XML is available (e.g. Windows dev box).</summary>
    public static readonly IndiDriverInfo[] Simulators =
    {
        new("indi_simulator_ccd", "CCD Simulator", "Simulateurs", "CCDs", null, true),
        new("indi_simulator_guide", "Guide Simulator", "Simulateurs", "CCDs", null, true),
        new("indi_simulator_telescope", "Telescope Simulator", "Simulateurs", "Telescopes", null, true),
        new("indi_simulator_focus", "Focuser Simulator", "Simulateurs", "Focusers", null, true),
        new("indi_simulator_wheel", "Filter Simulator", "Simulateurs", "Filter Wheels", null, true),
        new("indi_simulator_lightpanel", "Light Panel Simulator", "Simulateurs", "Auxiliary", null, true),
    };

    public static IReadOnlyList<IndiDriverInfo> Load(string folder = DefaultFolder, string binFolder = "/usr/bin")
    {
        var list = new Dictionary<string, IndiDriverInfo>();
        if (Directory.Exists(folder))
        {
            foreach (var file in Directory.GetFiles(folder, "*.xml"))
            {
                XDocument doc;
                try { doc = XDocument.Load(file); } catch { continue; }
                foreach (var group in doc.Descendants("devGroup"))
                {
                    var g = (string?)group.Attribute("group") ?? "";
                    foreach (var dev in group.Elements("device"))
                    {
                        var exec = dev.Element("driver")?.Value.Trim();
                        if (string.IsNullOrEmpty(exec)) continue;
                        var label = (string?)dev.Attribute("label") ?? exec;
                        var manufacturer = (string?)dev.Attribute("manufacturer") ?? (label.Contains("Simulator") ? "Simulateurs" : "Autres");
                        var installed = File.Exists(Path.Combine(binFolder, exec));
                        list.TryAdd(exec + "|" + label, new IndiDriverInfo(exec, label, manufacturer, g, dev.Element("version")?.Value, installed));
                    }
                }
            }
        }
        if (list.Count == 0) foreach (var s in Simulators) list[s.Executable + "|" + s.Label] = s;
        return list.Values.OrderBy(d => d.Manufacturer == "Simulateurs" ? 0 : 1).ThenBy(d => d.Manufacturer).ThenBy(d => d.Label).ToList();
    }
}

/// <summary>
/// Runs indiserver as a child process with a control FIFO so drivers can be started and stopped
/// at run time (the mechanism used by the official INDI Web Manager). Linux only.
/// </summary>
public sealed class IndiServerManager : IAsyncDisposable
{
    private readonly string _fifo;
    private readonly int _port;
    private Process? _process;
    private readonly HashSet<string> _running = new();
    public event Action<string>? Log;

    public IndiServerManager(int port = 7624, string fifo = "/tmp/astrohub-indififo")
    {
        _port = port; _fifo = fifo;
    }

    public static bool Supported => OperatingSystem.IsLinux() && File.Exists("/usr/bin/indiserver");
    public bool IsRunning => _process is { HasExited: false };
    public IReadOnlyCollection<string> RunningDrivers { get { lock (_running) return _running.ToList(); } }

    public async Task StartAsync(CancellationToken token = default)
    {
        if (IsRunning) return;
        if (!Supported) throw new PlatformNotSupportedException("indiserver n'est géré automatiquement que sous Linux.");
        // A previous instance (or the legacy astrohub-indi service) may hold the port.
        Run("pkill", "-f \"indiserver.*-p " + _port + "\"");
        if (File.Exists(_fifo)) File.Delete(_fifo);
        Run("mkfifo", _fifo);
        var psi = new ProcessStartInfo("/usr/bin/indiserver", $"-v -p {_port} -f {_fifo}")
        {
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false,
        };
        _process = Process.Start(psi) ?? throw new InvalidOperationException("indiserver n'a pas démarré.");
        _process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) Log?.Invoke(e.Data); };
        _process.BeginErrorReadLine();
        _process.BeginOutputReadLine();
        lock (_running) _running.Clear();
        await Task.Delay(500, token);
        if (_process.HasExited)
            throw new InvalidOperationException($"indiserver s'est arrêté au démarrage : le port {_port} est sans doute déjà utilisé par un autre indiserver (ancien service astrohub-indi ?).");
    }

    public async Task StartDriverAsync(string executable, string? deviceName = null, CancellationToken token = default)
    {
        lock (_running) if (_running.Contains(executable + "|" + deviceName)) return;
        await StartAsync(token);
        var cmd = deviceName is null ? $"start {executable}" : $"start {executable} -n \"{deviceName.Replace("\"", "")}\"";
        await WriteFifoAsync(cmd, token);
        lock (_running) _running.Add(executable + "|" + deviceName);
    }

    public async Task StopDriverAsync(string executable, string? deviceName = null, CancellationToken token = default)
    {
        if (!IsRunning) return;
        var cmd = deviceName is null ? $"stop {executable}" : $"stop {executable} -n \"{deviceName.Replace("\"", "")}\"";
        await WriteFifoAsync(cmd, token);
        lock (_running) _running.Remove(executable + "|" + deviceName);
    }

    private async Task WriteFifoAsync(string line, CancellationToken token)
    {
        Log?.Invoke("fifo: " + line);
        // Opening a FIFO for writing blocks until indiserver reads it; keep it bounded.
        var write = Task.Run(() => File.AppendAllText(_fifo, line + "\n"), token);
        if (await Task.WhenAny(write, Task.Delay(5000, token)) != write) throw new TimeoutException("indiserver ne lit pas sa FIFO.");
        await write;
    }

    private static void Run(string file, string args)
    {
        try { using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false }); p?.WaitForExit(3000); } catch { }
    }

    public ValueTask DisposeAsync()
    {
        try { if (IsRunning) _process!.Kill(entireProcessTree: true); } catch { }
        return ValueTask.CompletedTask;
    }
}
