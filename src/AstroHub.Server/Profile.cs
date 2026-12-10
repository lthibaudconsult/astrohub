// Licensed under the Mozilla Public License 2.0.
using System.Text.Json;
using System.Text.Json.Serialization;
using AstroHub.Astronomy;
using AstroHub.Equipment;

namespace AstroHub.Server;

public sealed class ObserverSettings
{
    public string Name { get; set; } = "Mon site";
    public double Latitude { get; set; } = 45.19;
    public double Longitude { get; set; } = 5.72;
    public double Elevation { get; set; } = 250;
    public Observer ToObserver() => new(Latitude, Longitude, Elevation, Name);
}

/// <summary>Which INDI driver and device play a role. Empty driver = role not used.</summary>
public sealed class RoleConfig
{
    public string? Driver { get; set; }
    public string? Device { get; set; }
    public bool IsSet => !string.IsNullOrWhiteSpace(Driver) || !string.IsNullOrWhiteSpace(Device);
}

/// <summary>Autoguiding configuration. Mode "none" (default) or "phd2" (PHD2 / compatible event server).</summary>
public sealed class GuiderSettings
{
    public string Mode { get; set; } = "none";
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 4400;
    public bool IsSet => Mode == "phd2";
}

public sealed class Profile
{
    /// <summary>"indi" (real drivers or INDI simulators) or "sim" (built-in simulated devices).</summary>
    public string Mode { get; set; } = "indi";
    public string IndiHost { get; set; } = "localhost";
    public int IndiPort { get; set; } = 7624;
    /// <summary>Let AstroHub start indiserver and the drivers itself (Linux, e.g. Raspberry Pi).</summary>
    public bool ManageIndiServer { get; set; } = true;
    public ObserverSettings Observer { get; set; } = new();
    public Dictionary<DeviceRole, RoleConfig> Roles { get; set; } = new();
    public GuiderSettings Guider { get; set; } = new();
    /// <summary>Langue de l'interface et des messages du serveur : "fr" (défaut) ou "en".</summary>
    public string Language { get; set; } = "fr";

    public static Profile Default(HubOptions o)
    {
        var p = new Profile
        {
            Mode = o.Simulated ? "sim" : "indi",
            IndiHost = o.IndiHost, IndiPort = o.IndiPort,
            ManageIndiServer = OperatingSystem.IsLinux() && o.IndiHost is "localhost" or "127.0.0.1",
        };
        p.Roles[DeviceRole.Main] = new RoleConfig { Driver = "indi_simulator_ccd", Device = o.MainCamera };
        p.Roles[DeviceRole.Mount] = new RoleConfig { Driver = "indi_simulator_telescope", Device = o.Mount };
        if (!string.IsNullOrWhiteSpace(o.GuideCamera)) p.Roles[DeviceRole.Guide] = new RoleConfig { Device = o.GuideCamera };
        return p;
    }
}

/// <summary>Small JSON file store next to the captures (profile.json, plans.json).</summary>
public sealed class JsonStore<T>(string path, Func<T> fallback) where T : class
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };
    private readonly object _lock = new();

    public T Load()
    {
        lock (_lock)
        {
            try { if (File.Exists(path)) return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? fallback(); }
            catch { /* corrupted file: start from defaults, keep a copy */ try { File.Copy(path, path + ".bad", true); } catch { } }
            return fallback();
        }
    }

    public void Save(T value)
    {
        lock (_lock)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
            File.Move(tmp, path, overwrite: true);
        }
    }
}
