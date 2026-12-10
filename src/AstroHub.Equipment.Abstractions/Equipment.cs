// Licensed under the Mozilla Public License 2.0.
namespace AstroHub.Equipment;

/// <summary>
/// Equipment roles, modelled on N.I.N.A.'s equipment tabs. A camera is never "the camera":
/// it plays a role (main imaging, guiding, finder, spectrograph slit viewer).
/// </summary>
public enum DeviceRole { Main, Guide, Finder, SlitViewer, Mount, Focuser, FilterWheel, FlatPanel, Guider }

public static class DeviceRoles
{
    public static readonly DeviceRole[] Cameras = { DeviceRole.Main, DeviceRole.Guide, DeviceRole.Finder, DeviceRole.SlitViewer };
    public static bool IsCamera(this DeviceRole role) => Cameras.Contains(role);
}

public interface IDevice
{
    string Name { get; }
    bool IsConnected { get; }
    Task ConnectAsync(CancellationToken token = default);
    Task DisconnectAsync(CancellationToken token = default);
}

/// <summary>An image as delivered by the driver (FITS bytes for INDI cameras).</summary>
public sealed record ImageFrame(byte[] Data, string Format, DateTimeOffset StartedUtc, double ExposureSeconds, string DeviceName);

public sealed record ExposureRequest(double Seconds, int? Gain = null, int? Offset = null, int Binning = 1, string FrameType = "LIGHT");

public interface ICamera : IDevice
{
    Task<ImageFrame> ExposeAsync(ExposureRequest request, CancellationToken token = default);
    /// <summary>Sensor temperature in °C, or null when the camera has no sensor probe.</summary>
    double? Temperature { get; }
    bool CanCool { get; }
    Task SetCoolingAsync(double? targetCelsius, CancellationToken token = default);
}

public sealed record EquatorialCoordinates(double RaHours, double DecDegrees)
{
    public override string ToString() => $"RA {RaHours:0.0000} h, Dec {DecDegrees:+0.000;-0.000} deg";
}

public interface IMount : IDevice
{
    Task<EquatorialCoordinates> GetCoordinatesAsync(CancellationToken token = default);
    /// <summary>Slews to J2000 coordinates (the mount implementation converts to its own epoch).</summary>
    Task SlewAsync(EquatorialCoordinates target, CancellationToken token = default);
    /// <summary>Tells the mount its true J2000 pointing (plate-solve result), without moving. Used for auto-goto.</summary>
    Task SyncAsync(EquatorialCoordinates actual, CancellationToken token = default);
    Task ParkAsync(CancellationToken token = default);
    bool IsParked { get; }
}

public interface IFocuser : IDevice
{
    int? Position { get; }
    double? Temperature { get; }
    Task MoveToAsync(int position, CancellationToken token = default);
}

public interface IFilterWheel : IDevice
{
    IReadOnlyList<string> FilterNames { get; }
    /// <summary>Zero-based slot index.</summary>
    int? CurrentSlot { get; }
    Task SelectAsync(int slot, CancellationToken token = default);
}

/// <summary>Flat panel / light box, optionally with a motorised cover (Flip-Flat style).</summary>
public interface IFlatPanel : IDevice
{
    bool? LightOn { get; }
    int? Brightness { get; }
    bool HasCover { get; }
    bool? CoverOpen { get; }
    Task SetLightAsync(bool on, int? brightness = null, CancellationToken token = default);
    Task SetCoverAsync(bool open, CancellationToken token = default);
}

/// <summary>Role-aware access to the connected equipment, injected into sequence items.</summary>
public interface IEquipmentRegistry
{
    ICamera? GetCamera(DeviceRole role);
    IMount? Mount { get; }
    IFocuser? Focuser { get; }
    IFilterWheel? FilterWheel { get; }
    IFlatPanel? FlatPanel { get; }
    /// <summary>Guiding software (PHD2 or compatible), not a camera.</summary>
    IGuider? Guider { get; }
    IEnumerable<(DeviceRole Role, IDevice Device)> Assigned { get; }
    IEnumerable<IDevice> All { get; }
}

public sealed class EquipmentRegistry : IEquipmentRegistry
{
    private readonly Dictionary<DeviceRole, IDevice> _devices = new();

    public EquipmentRegistry Set(DeviceRole role, IDevice device)
    {
        var ok = role switch
        {
            DeviceRole.Mount => device is IMount,
            DeviceRole.Focuser => device is IFocuser,
            DeviceRole.FilterWheel => device is IFilterWheel,
            DeviceRole.FlatPanel => device is IFlatPanel,
            DeviceRole.Guider => device is IGuider,
            _ => device is ICamera,
        };
        if (!ok) throw new ArgumentException($"{device.GetType().Name} cannot play role {role}");
        _devices[role] = device;
        return this;
    }

    public EquipmentRegistry SetCamera(DeviceRole role, ICamera camera) => Set(role, camera);
    public EquipmentRegistry SetMount(IMount mount) => Set(DeviceRole.Mount, mount);

    public ICamera? GetCamera(DeviceRole role) => _devices.TryGetValue(role, out var d) ? d as ICamera : null;
    public IMount? Mount => _devices.TryGetValue(DeviceRole.Mount, out var d) ? d as IMount : null;
    public IFocuser? Focuser => _devices.TryGetValue(DeviceRole.Focuser, out var d) ? d as IFocuser : null;
    public IFilterWheel? FilterWheel => _devices.TryGetValue(DeviceRole.FilterWheel, out var d) ? d as IFilterWheel : null;
    public IFlatPanel? FlatPanel => _devices.TryGetValue(DeviceRole.FlatPanel, out var d) ? d as IFlatPanel : null;
    public IGuider? Guider => _devices.TryGetValue(DeviceRole.Guider, out var d) ? d as IGuider : null;
    public IEnumerable<(DeviceRole Role, IDevice Device)> Assigned => _devices.Select(kv => (kv.Key, kv.Value)).OrderBy(x => x.Key);
    public IEnumerable<IDevice> All => _devices.Values.Distinct();
}
