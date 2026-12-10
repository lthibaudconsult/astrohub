// Licensed under the Mozilla Public License 2.0.
namespace AstroHub.Equipment;

/// <summary>Hint given to the solver to speed it up: an approximate centre and field size.</summary>
public sealed record SolveHint(double? RaHours = null, double? DecDegrees = null, double? FovDegrees = null, double? PixelScaleArcsec = null);

/// <summary>Result of a plate solve. Coordinates are J2000.</summary>
public sealed record SolveResult(
    bool Success,
    double RaHours,
    double DecDegrees,
    double RotationDeg,
    double PixelScaleArcsec,
    double FovWidthDeg,
    double FovHeightDeg,
    string Engine,
    double ElapsedSeconds,
    string? Error = null)
{
    public static SolveResult Fail(string engine, string error, double elapsed = 0) =>
        new(false, 0, 0, 0, 0, 0, 0, engine, elapsed, error);
}

/// <summary>Solves the sky position of a captured frame. Implementations wrap ASTAP, astrometry.net, or a simulator.</summary>
public interface IPlateSolver
{
    string Engine { get; }
    bool Available { get; }
    Task<SolveResult> SolveAsync(byte[] imageData, string format, SolveHint? hint, CancellationToken token = default);
}

/// <summary>Angular helpers shared by auto-goto and the solvers.</summary>
public static class SkyMath
{
    /// <summary>Great-circle separation between two J2000 positions, in arc-minutes.</summary>
    public static double SeparationArcmin(double ra1Hours, double dec1Deg, double ra2Hours, double dec2Deg)
    {
        double d2r = Math.PI / 180;
        double a1 = ra1Hours * 15 * d2r, d1 = dec1Deg * d2r, a2 = ra2Hours * 15 * d2r, d2 = dec2Deg * d2r;
        double x = Math.Sin(d1) * Math.Sin(d2) + Math.Cos(d1) * Math.Cos(d2) * Math.Cos(a1 - a2);
        return Math.Acos(Math.Clamp(x, -1, 1)) / d2r * 60;
    }
}

/// <summary>
/// Solver for the built-in simulation mode and tests: returns the mount's true pointing (from a
/// provider) plus a little jitter, so the whole auto-goto loop can be exercised without a real sky.
/// </summary>
public sealed class SimulatedPlateSolver(Func<EquatorialCoordinates?> truth, double jitterArcmin = 0.4) : IPlateSolver
{
    private readonly Random _random = new(11);
    public string Engine => "Simulator";
    public bool Available => true;

    public async Task<SolveResult> SolveAsync(byte[] imageData, string format, SolveHint? hint, CancellationToken token = default)
    {
        await Task.Delay(300, token); // a real solve takes a moment
        var t = truth();
        if (t is null) return SolveResult.Fail(Engine, "no simulated position (no mount)");
        double jd = jitterArcmin / 60.0;
        double dec = t.DecDegrees + (_random.NextDouble() - 0.5) * 2 * jd;
        double ra = t.RaHours + (_random.NextDouble() - 0.5) * 2 * jd / 15.0 / Math.Max(0.1, Math.Cos(dec * Math.PI / 180));
        return new SolveResult(true, ra, dec, _random.NextDouble() * 360, 1.5, 1.0, 0.75, Engine, 0.3);
    }
}
