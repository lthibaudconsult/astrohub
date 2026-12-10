// Licensed under the Mozilla Public License 2.0.
using AstroHub.Astronomy;

namespace AstroHub.Equipment.Indi;

public abstract class IndiDevice(IndiClient client, string deviceName) : IDevice
{
    protected IndiClient Client { get; } = client;
    public string Name { get; } = deviceName;
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public bool IsConnected => Client.GetProperty(Name, "CONNECTION")?.IsOn("CONNECT") == true;

    public virtual Task ConnectAsync(CancellationToken token = default) => Client.ConnectDeviceAsync(Name, CommandTimeout, token);

    public Task DisconnectAsync(CancellationToken token = default) =>
        Client.SetSwitchAsync(Name, "CONNECTION", new Dictionary<string, bool> { ["CONNECT"] = false, ["DISCONNECT"] = true }, token);

    protected double? Number(string property, string element)
    {
        var p = Client.GetProperty(Name, property);
        if (p == null || !p.Elements.ContainsKey(element)) return null;
        try { return p.GetNumber(element); } catch { return null; }
    }

    protected Task Switch(string property, string on, IEnumerable<string> offs, CancellationToken token)
    {
        var values = offs.ToDictionary(o => o, _ => false);
        values[on] = true;
        return Client.SetSwitchAsync(Name, property, values, token);
    }
}

/// <summary>Any INDI CCD/CMOS driver using the standard CCD_EXPOSURE and CCD1 properties.</summary>
public sealed class IndiCamera(IndiClient client, string deviceName) : IndiDevice(client, deviceName), ICamera
{
    public double? Temperature => Number("CCD_TEMPERATURE", "CCD_TEMPERATURE_VALUE");
    public bool CanCool => Client.GetProperty(Name, "CCD_TEMPERATURE") is { Permission: not "ro" };

    public override async Task ConnectAsync(CancellationToken token = default)
    {
        await base.ConnectAsync(token);
        await Client.EnableBlobAsync(Name, "Also", token);
        await Client.WaitForPropertyAsync(Name, "CCD_EXPOSURE", CommandTimeout, token);
        // Images come back to us; never let a driver keep them only on the Pi's disk.
        if (Client.GetProperty(Name, "UPLOAD_MODE") is { } upload && !upload.IsOn("UPLOAD_CLIENT"))
            await Switch("UPLOAD_MODE", "UPLOAD_CLIENT", new[] { "UPLOAD_LOCAL", "UPLOAD_BOTH" }, token);
    }

    public async Task SetCoolingAsync(double? targetCelsius, CancellationToken token = default)
    {
        if (Client.GetProperty(Name, "CCD_COOLER") != null)
            await Switch("CCD_COOLER", targetCelsius is null ? "COOLER_OFF" : "COOLER_ON", new[] { "COOLER_ON", "COOLER_OFF" }, token);
        if (targetCelsius is { } t)
            await Client.SetNumberAsync(Name, "CCD_TEMPERATURE", new Dictionary<string, double> { ["CCD_TEMPERATURE_VALUE"] = t }, token);
    }

    public async Task<ImageFrame> ExposeAsync(ExposureRequest request, CancellationToken token = default)
    {
        if (request.Gain is { } gain && Client.GetProperty(Name, "CCD_GAIN") != null)
            await Client.SetNumberAsync(Name, "CCD_GAIN", new Dictionary<string, double> { ["GAIN"] = gain }, token);
        if (request.Binning >= 1 && Client.GetProperty(Name, "CCD_BINNING") != null)
            await Client.SetNumberAsync(Name, "CCD_BINNING", new Dictionary<string, double> { ["HOR_BIN"] = request.Binning, ["VER_BIN"] = request.Binning }, token);
        if (Client.GetProperty(Name, "CCD_FRAME_TYPE") != null)
        {
            var frame = "FRAME_" + request.FrameType.ToUpperInvariant() switch { "DARK" => "DARK", "FLAT" => "FLAT", "BIAS" => "BIAS", _ => "LIGHT" };
            await Switch("CCD_FRAME_TYPE", frame, new[] { "FRAME_LIGHT", "FRAME_BIAS", "FRAME_DARK", "FRAME_FLAT" }, token);
        }

        // Cheap and idempotent: without it indiserver never forwards the image to this client.
        await Client.EnableBlobAsync(Name, "Also", token);

        var start = DateTimeOffset.UtcNow;
        var timeout = TimeSpan.FromSeconds(request.Seconds) + CommandTimeout + TimeSpan.FromSeconds(30);
        try
        {
            var blob = await Client.SendAndWaitAsync(Name, "CCD1",
                t => Client.SetNumberAsync(Name, "CCD_EXPOSURE", new Dictionary<string, double> { ["CCD_EXPOSURE_VALUE"] = request.Seconds }, t),
                p => p.Blobs.ContainsKey("CCD1") && p.Blobs["CCD1"].Data.Length > 0,
                timeout, token);
            var (data, format) = blob.Blobs["CCD1"];
            return new ImageFrame(data, format, start, request.Seconds, Name);
        }
        catch (OperationCanceledException)
        {
            try { await Client.SetSwitchAsync(Name, "CCD_ABORT_EXPOSURE", new Dictionary<string, bool> { ["ABORT"] = true }, CancellationToken.None); } catch { }
            throw;
        }
    }
}

/// <summary>Any INDI telescope driver using EQUATORIAL_EOD_COORD (JNow) and ON_COORD_SET.</summary>
public sealed class IndiMount(IndiClient client, string deviceName) : IndiDevice(client, deviceName), IMount
{
    public TimeSpan SlewTimeout { get; set; } = TimeSpan.FromMinutes(5);
    public bool IsParked => Client.GetProperty(Name, "TELESCOPE_PARK")?.IsOn("PARK") == true;

    public override async Task ConnectAsync(CancellationToken token = default)
    {
        await base.ConnectAsync(token);
        await Client.WaitForPropertyAsync(Name, "EQUATORIAL_EOD_COORD", CommandTimeout, token);
    }

    /// <summary>Current position, converted back to J2000.</summary>
    public Task<EquatorialCoordinates> GetCoordinatesAsync(CancellationToken token = default)
    {
        var p = Client.GetProperty(Name, "EQUATORIAL_EOD_COORD") ?? throw new IndiException($"{Name}: no EQUATORIAL_EOD_COORD");
        var (ra, dec) = Astro.PrecessToJ2000(p.GetNumber("RA") * 15, p.GetNumber("DEC"), DateTimeOffset.UtcNow);
        return Task.FromResult(new EquatorialCoordinates(ra / 15, dec));
    }

    public async Task ParkAsync(CancellationToken token = default)
    {
        if (Client.GetProperty(Name, "TELESCOPE_PARK") == null) throw new IndiException($"{Name} cannot park");
        await Client.SendAndWaitAsync(Name, "TELESCOPE_PARK",
            t => Switch("TELESCOPE_PARK", "PARK", new[] { "PARK", "UNPARK" }, t),
            p => p.IsOn("PARK") && p.State == IndiState.Ok, SlewTimeout, token);
    }

    /// <summary>Slews to J2000 coordinates (precessed to the equinox of date for the driver).</summary>
    public async Task SlewAsync(EquatorialCoordinates target, CancellationToken token = default)
    {
        if (IsParked)
            await Client.SendAndWaitAsync(Name, "TELESCOPE_PARK",
                t => Switch("TELESCOPE_PARK", "UNPARK", new[] { "PARK", "UNPARK" }, t),
                p => p.IsOn("UNPARK") && p.State == IndiState.Ok, CommandTimeout, token);

        if (Client.GetProperty(Name, "ON_COORD_SET") is { } coordSet && !coordSet.IsOn("TRACK"))
            await Switch("ON_COORD_SET", "TRACK", new[] { "TRACK", "SLEW", "SYNC" }, token);

        var (raNow, decNow) = Astro.PrecessFromJ2000(target.RaHours * 15, target.DecDegrees, DateTimeOffset.UtcNow);
        var jnow = new EquatorialCoordinates(raNow / 15, decNow);
        var sawBusy = false;
        using var abortOnCancel = token.Register(() =>
        {
            _ = Client.SetSwitchAsync(Name, "TELESCOPE_ABORT_MOTION", new Dictionary<string, bool> { ["ABORT"] = true }, CancellationToken.None);
        });
        await Client.SendAndWaitAsync(Name, "EQUATORIAL_EOD_COORD",
            t => Client.SetNumberAsync(Name, "EQUATORIAL_EOD_COORD", new Dictionary<string, double> { ["RA"] = jnow.RaHours, ["DEC"] = jnow.DecDegrees }, t),
            p =>
            {
                if (p.State == IndiState.Busy) { sawBusy = true; return false; }
                return p.State == IndiState.Ok && (sawBusy || Close(p, jnow));
            },
            SlewTimeout, token);
    }

    /// <summary>Syncs the mount to a J2000 position (plate-solve result): ON_COORD_SET=SYNC, write coords, restore TRACK.</summary>
    public async Task SyncAsync(EquatorialCoordinates actual, CancellationToken token = default)
    {
        var (raNow, decNow) = Astro.PrecessFromJ2000(actual.RaHours * 15, actual.DecDegrees, DateTimeOffset.UtcNow);
        var jnow = new EquatorialCoordinates(raNow / 15, decNow);
        if (Client.GetProperty(Name, "ON_COORD_SET") is { } coordSet && !coordSet.IsOn("SYNC"))
            await Switch("ON_COORD_SET", "SYNC", new[] { "TRACK", "SLEW", "SYNC" }, token);
        await Client.SendAndWaitAsync(Name, "EQUATORIAL_EOD_COORD",
            t => Client.SetNumberAsync(Name, "EQUATORIAL_EOD_COORD", new Dictionary<string, double> { ["RA"] = jnow.RaHours, ["DEC"] = jnow.DecDegrees }, t),
            p => p.State is IndiState.Ok or IndiState.Idle, CommandTimeout, token);
        if (Client.GetProperty(Name, "ON_COORD_SET") != null)
            await Switch("ON_COORD_SET", "TRACK", new[] { "TRACK", "SLEW", "SYNC" }, token);
    }

    private static bool Close(IndiProperty p, EquatorialCoordinates t) =>
        Math.Abs(p.GetNumber("RA") - t.RaHours) < 0.01 && Math.Abs(p.GetNumber("DEC") - t.DecDegrees) < 0.1;
}

public sealed class IndiFocuser(IndiClient client, string deviceName) : IndiDevice(client, deviceName), IFocuser
{
    public int? Position => Number("ABS_FOCUS_POSITION", "FOCUS_ABSOLUTE_POSITION") is { } p ? (int)Math.Round(p) : null;
    public double? Temperature => Number("FOCUS_TEMPERATURE", "TEMPERATURE");

    public Task MoveToAsync(int position, CancellationToken token = default) =>
        Client.SendAndWaitAsync(Name, "ABS_FOCUS_POSITION",
            t => Client.SetNumberAsync(Name, "ABS_FOCUS_POSITION", new Dictionary<string, double> { ["FOCUS_ABSOLUTE_POSITION"] = position }, t),
            p => p.State == IndiState.Ok, TimeSpan.FromMinutes(3), token);
}

/// <summary>Standalone filter wheel, or the wheel built into a camera driver (same properties).</summary>
public sealed class IndiFilterWheel(IndiClient client, string deviceName) : IndiDevice(client, deviceName), IFilterWheel
{
    public IReadOnlyList<string> FilterNames =>
        Client.GetProperty(Name, "FILTER_NAME") is { } p ? p.Elements.OrderBy(e => SlotOf(e.Key)).Select(e => e.Value).ToList() : Array.Empty<string>();

    public int? CurrentSlot => Number("FILTER_SLOT", "FILTER_SLOT_VALUE") is { } v ? (int)v - 1 : null;

    public Task SelectAsync(int slot, CancellationToken token = default) =>
        Client.SendAndWaitAsync(Name, "FILTER_SLOT",
            t => Client.SetNumberAsync(Name, "FILTER_SLOT", new Dictionary<string, double> { ["FILTER_SLOT_VALUE"] = slot + 1 }, t),
            p => p.State == IndiState.Ok, TimeSpan.FromMinutes(2), token);

    private static int SlotOf(string key) => int.TryParse(new string(key.Where(char.IsDigit).ToArray()), out var n) ? n : 0;
}

/// <summary>INDI light box (FLAT_LIGHT_*) with optional dust cap (CAP_PARK), e.g. Flip-Flat.</summary>
public sealed class IndiFlatPanel(IndiClient client, string deviceName) : IndiDevice(client, deviceName), IFlatPanel
{
    public bool? LightOn => Client.GetProperty(Name, "FLAT_LIGHT_CONTROL") is { } p ? p.IsOn("FLAT_LIGHT_ON") : null;
    public int? Brightness => Number("FLAT_LIGHT_INTENSITY", "FLAT_LIGHT_INTENSITY_VALUE") is { } v ? (int)v : null;
    public bool HasCover => Client.GetProperty(Name, "CAP_PARK") != null;
    public bool? CoverOpen => Client.GetProperty(Name, "CAP_PARK") is { } p ? p.IsOn("UNPARK") : null;

    public async Task SetLightAsync(bool on, int? brightness = null, CancellationToken token = default)
    {
        await Switch("FLAT_LIGHT_CONTROL", on ? "FLAT_LIGHT_ON" : "FLAT_LIGHT_OFF", new[] { "FLAT_LIGHT_ON", "FLAT_LIGHT_OFF" }, token);
        if (brightness is { } b && Client.GetProperty(Name, "FLAT_LIGHT_INTENSITY") != null)
            await Client.SetNumberAsync(Name, "FLAT_LIGHT_INTENSITY", new Dictionary<string, double> { ["FLAT_LIGHT_INTENSITY_VALUE"] = b }, token);
    }

    public async Task SetCoverAsync(bool open, CancellationToken token = default)
    {
        if (!HasCover) return;
        await Client.SendAndWaitAsync(Name, "CAP_PARK",
            t => Switch("CAP_PARK", open ? "UNPARK" : "PARK", new[] { "PARK", "UNPARK" }, t),
            p => p.State == IndiState.Ok, TimeSpan.FromMinutes(1), token);
    }
}
