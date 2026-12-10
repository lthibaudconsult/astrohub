// Licensed under the Mozilla Public License 2.0.
namespace AstroHub.Equipment.Simulation;

/// <summary>In-memory camera for tests and demos without any driver.</summary>
public sealed class SimulatedCamera(string name, TimeProvider? time = null) : ICamera
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private double? _target;
    public string Name { get; } = name;
    public bool IsConnected { get; private set; }
    public int ExposureCount { get; private set; }
    public List<ExposureRequest> Requests { get; } = new();
    /// <summary>Speeds up exposures in tests (0.001 = 1 ms per simulated second).</summary>
    public double TimeScale { get; set; } = 1.0;
    public Func<ExposureRequest, Exception?>? FailWhen { get; set; }
    public double? Temperature => _target ?? 18.0;
    public bool CanCool => true;

    public Task ConnectAsync(CancellationToken token = default) { IsConnected = true; return Task.CompletedTask; }
    public Task DisconnectAsync(CancellationToken token = default) { IsConnected = false; return Task.CompletedTask; }
    public Task SetCoolingAsync(double? targetCelsius, CancellationToken token = default) { _target = targetCelsius; return Task.CompletedTask; }

    public async Task<ImageFrame> ExposeAsync(ExposureRequest request, CancellationToken token = default)
    {
        if (!IsConnected) throw new InvalidOperationException($"{Name} is not connected");
        if (FailWhen?.Invoke(request) is { } error) throw error;
        var start = _time.GetUtcNow();
        await Task.Delay(TimeSpan.FromSeconds(request.Seconds * TimeScale), _time, token);
        ExposureCount++;
        lock (Requests) Requests.Add(request);
        var flat = request.FrameType.Equals("FLAT", StringComparison.OrdinalIgnoreCase);
        return new ImageFrame(SyntheticFits.Create(640, 480, request.Seconds, ExposureCount, flat), ".fits", start, request.Seconds, Name);
    }
}

public sealed class SimulatedMount(string name) : IMount
{
    private EquatorialCoordinates _believed = new(0, 90);
    // Mechanical pointing error: the true sky position is the believed one plus this offset.
    // Auto-goto shrinks it through sync, so the simulator lets us exercise the whole loop.
    private double _offRaHours = 0.08, _offDecDeg = 0.6;
    public string Name { get; } = name;
    public bool IsConnected { get; private set; }
    public bool IsParked { get; private set; }
    public List<EquatorialCoordinates> SlewHistory { get; } = new();

    /// <summary>Where the mount is really pointing (believed + mechanical offset); read by the simulated solver.</summary>
    public EquatorialCoordinates TrueSky => new(_believed.RaHours + _offRaHours, _believed.DecDegrees + _offDecDeg);

    public Task ConnectAsync(CancellationToken token = default) { IsConnected = true; return Task.CompletedTask; }
    public Task DisconnectAsync(CancellationToken token = default) { IsConnected = false; return Task.CompletedTask; }
    public Task<EquatorialCoordinates> GetCoordinatesAsync(CancellationToken token = default) => Task.FromResult(_believed);
    public Task ParkAsync(CancellationToken token = default) { IsParked = true; _believed = new(0, 90); return Task.CompletedTask; }

    public Task SlewAsync(EquatorialCoordinates target, CancellationToken token = default)
    {
        if (!IsConnected) throw new InvalidOperationException($"{Name} is not connected");
        IsParked = false;
        _believed = target;
        SlewHistory.Add(target);
        return Task.CompletedTask;
    }

    public Task SyncAsync(EquatorialCoordinates actual, CancellationToken token = default)
    {
        // The true pointing does not move; only the mount's belief is reset, so the offset absorbs the difference.
        var trueSky = TrueSky;
        _believed = actual;
        _offRaHours = trueSky.RaHours - actual.RaHours;
        _offDecDeg = trueSky.DecDegrees - actual.DecDegrees;
        return Task.CompletedTask;
    }
}

public sealed class SimulatedFocuser(string name) : IFocuser
{
    public string Name { get; } = name;
    public bool IsConnected { get; private set; }
    public int? Position { get; private set; } = 25000;
    public double? Temperature => 9.5;
    public Task ConnectAsync(CancellationToken token = default) { IsConnected = true; return Task.CompletedTask; }
    public Task DisconnectAsync(CancellationToken token = default) { IsConnected = false; return Task.CompletedTask; }
    public Task MoveToAsync(int position, CancellationToken token = default) { Position = position; return Task.CompletedTask; }
}

public sealed class SimulatedFilterWheel(string name, params string[] filters) : IFilterWheel
{
    public string Name { get; } = name;
    public bool IsConnected { get; private set; }
    public IReadOnlyList<string> FilterNames { get; } = filters.Length > 0 ? filters : new[] { "L", "R", "G", "B", "Ha", "OIII", "SII" };
    public int? CurrentSlot { get; private set; } = 0;
    public List<int> History { get; } = new();
    public Task ConnectAsync(CancellationToken token = default) { IsConnected = true; return Task.CompletedTask; }
    public Task DisconnectAsync(CancellationToken token = default) { IsConnected = false; return Task.CompletedTask; }
    public Task SelectAsync(int slot, CancellationToken token = default)
    {
        if (slot < 0 || slot >= FilterNames.Count) throw new ArgumentOutOfRangeException(nameof(slot));
        CurrentSlot = slot; History.Add(slot); return Task.CompletedTask;
    }
}

public sealed class SimulatedFlatPanel(string name) : IFlatPanel
{
    public string Name { get; } = name;
    public bool IsConnected { get; private set; }
    public bool? LightOn { get; private set; } = false;
    public int? Brightness { get; private set; } = 128;
    public bool HasCover => true;
    public bool? CoverOpen { get; private set; } = true;
    public Task ConnectAsync(CancellationToken token = default) { IsConnected = true; return Task.CompletedTask; }
    public Task DisconnectAsync(CancellationToken token = default) { IsConnected = false; return Task.CompletedTask; }
    public Task SetLightAsync(bool on, int? brightness = null, CancellationToken token = default) { LightOn = on; if (brightness is { } b) Brightness = b; return Task.CompletedTask; }
    public Task SetCoverAsync(bool open, CancellationToken token = default) { CoverOpen = open; return Task.CompletedTask; }
}

/// <summary>Builds a small 16-bit FITS star field (or an even flat) so previews look like real frames.</summary>
public static class SyntheticFits
{
    public static byte[] Create(int width, int height, double exposureSeconds, int seed, bool flat = false)
    {
        var rnd = new Random(42 + seed % 3);
        var img = new double[width * height];
        var background = flat ? 26000 : 800 + 40 * exposureSeconds;
        var noise = new Random(seed);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                var vignette = flat ? 1 - 0.25 * (Math.Pow((x - width / 2.0) / width, 2) + Math.Pow((y - height / 2.0) / height, 2)) * 4 : 1;
                img[y * width + x] = background * vignette + (noise.NextDouble() - 0.5) * (flat ? 400 : 60);
            }
        if (!flat)
            for (var s = 0; s < 180; s++)
            {
                double cx = rnd.NextDouble() * width, cy = rnd.NextDouble() * height;
                var amp = Math.Pow(rnd.NextDouble(), 4) * 50000 * Math.Min(1, exposureSeconds / 5 + 0.2) + 300;
                var sigma = 1.3 + rnd.NextDouble() * 0.4;
                for (var y = (int)Math.Max(0, cy - 8); y < Math.Min(height, cy + 8); y++)
                    for (var x = (int)Math.Max(0, cx - 8); x < Math.Min(width, cx + 8); x++)
                        img[y * width + x] += amp * Math.Exp(-((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (2 * sigma * sigma));
            }
        var header = new System.Text.StringBuilder();
        void Card(string k, string v) => header.Append($"{k,-8}= {v,20}".PadRight(80));
        Card("SIMPLE", "T"); Card("BITPIX", "16"); Card("NAXIS", "2");
        Card("NAXIS1", width.ToString()); Card("NAXIS2", height.ToString());
        Card("BZERO", "32768"); Card("BSCALE", "1");
        Card("EXPTIME", exposureSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        header.Append("END".PadRight(80));
        while (header.Length % 2880 != 0) header.Append(' ');
        var head = System.Text.Encoding.ASCII.GetBytes(header.ToString());
        var dataLen = width * height * 2;
        var padded = (dataLen + 2879) / 2880 * 2880;
        var bytes = new byte[head.Length + padded];
        head.CopyTo(bytes, 0);
        for (var i = 0; i < img.Length; i++)
        {
            var v = (short)(Math.Clamp(img[i], 0, 65535) - 32768);
            bytes[head.Length + 2 * i] = (byte)(v >> 8);
            bytes[head.Length + 2 * i + 1] = (byte)v;
        }
        return bytes;
    }
}
