// Licensed under the Mozilla Public License 2.0.
namespace AstroHub.Equipment;

/// <summary>Guider application states, as reported by PHD2's AppState event / get_app_state.</summary>
public enum GuiderState { Stopped, Selected, Calibrating, Guiding, LostLock, Paused, Looping, Unknown }

/// <summary>Settling criteria (PHD2 "settle" object): within <see cref="Pixels"/> for <see cref="TimeSeconds"/>, give up after <see cref="TimeoutSeconds"/>.</summary>
public sealed record SettleSettings(double Pixels = 1.5, double TimeSeconds = 10, double TimeoutSeconds = 60);

/// <summary>Running guiding error, in pixels (and arc-seconds when the pixel scale is known).</summary>
public sealed record GuideStats(double RaRms, double DecRms, double TotalRms, double? PixelScale, int Steps)
{
    public double? TotalArcsec => PixelScale is { } s ? TotalRms * s : null;
}

/// <summary>
/// Autoguiding software (PHD2, or a PHD2-compatible event server). Guiding itself happens in that
/// application; AstroHub only starts, stops, dithers and waits for settling.
/// </summary>
public interface IGuider : IDevice
{
    GuiderState State { get; }
    GuideStats? Stats { get; }
    /// <summary>Starts guiding (selecting a star and calibrating if needed) and waits until settled.</summary>
    Task StartGuidingAsync(SettleSettings settle, bool recalibrate = false, CancellationToken token = default);
    Task StopGuidingAsync(CancellationToken token = default);
    /// <summary>Moves the lock position by up to <paramref name="pixels"/> and waits until settled.</summary>
    Task DitherAsync(double pixels, bool raOnly, SettleSettings settle, CancellationToken token = default);
}

/// <summary>In-memory guider for the simulation mode and tests.</summary>
public sealed class SimulatedGuider(string name = "Guider Simulator") : IGuider
{
    private readonly Random _random = new(7);
    public string Name { get; } = name;
    public bool IsConnected { get; private set; }
    public GuiderState State { get; private set; } = GuiderState.Stopped;
    public GuideStats? Stats { get; private set; }
    /// <summary>Divides every simulated delay (tests use a large value).</summary>
    public double TimeScale { get; set; } = 1;
    public int DitherCount { get; private set; }

    public Task ConnectAsync(CancellationToken token = default) { IsConnected = true; return Task.CompletedTask; }
    public Task DisconnectAsync(CancellationToken token = default) { IsConnected = false; State = GuiderState.Stopped; return Task.CompletedTask; }

    public async Task StartGuidingAsync(SettleSettings settle, bool recalibrate = false, CancellationToken token = default)
    {
        Ensure();
        if (State == GuiderState.Guiding && !recalibrate) return;
        State = GuiderState.Calibrating;
        await Delay(5, token);
        State = GuiderState.Guiding;
        await Delay(Math.Min(settle.TimeSeconds, 3), token);
        Stats = new GuideStats(0.35 + _random.NextDouble() * 0.1, 0.3 + _random.NextDouble() * 0.1, 0.5, 1.2, 50);
    }

    public Task StopGuidingAsync(CancellationToken token = default) { State = GuiderState.Stopped; return Task.CompletedTask; }

    public async Task DitherAsync(double pixels, bool raOnly, SettleSettings settle, CancellationToken token = default)
    {
        Ensure();
        if (State != GuiderState.Guiding) throw new InvalidOperationException("Le guidage n'est pas actif : impossible de faire un dither.");
        DitherCount++;
        await Delay(Math.Min(settle.TimeSeconds, 3), token);
    }

    private void Ensure() { if (!IsConnected) throw new InvalidOperationException($"{Name} n'est pas connecté."); }
    private Task Delay(double seconds, CancellationToken token) => Task.Delay(TimeSpan.FromSeconds(seconds / TimeScale), token);
}
