// Licensed under the Mozilla Public License 2.0.
using System.Diagnostics;
using System.Globalization;
using AstroHub.Equipment;

namespace AstroHub.Equipment.Indi;

/// <summary>
/// Plate solver that drives ASTAP (preferred) or astrometry.net's solve-field, two standard open
/// tools. Written from their public command-line interfaces; it contains no ASIAIR code. If neither
/// is installed, <see cref="Available"/> is false and solving reports a clear message.
/// </summary>
public sealed class ExternalPlateSolver : IPlateSolver
{
    private readonly string? _astap;
    private readonly string? _solveField;
    private readonly bool _preferAstrometry;

    /// <param name="prefer">"astrometry" (default, local astrometry.net like the ASIAIR) or "astap".</param>
    public ExternalPlateSolver(string? astapPath = null, string? solveFieldPath = null, string prefer = "astrometry")
    {
        _astap = astapPath ?? Which("astap_cli") ?? Which("astap");
        _solveField = solveFieldPath ?? Which("solve-field");
        _preferAstrometry = prefer != "astap";
    }

    /// <summary>True when the preferred engine should be astrometry.net and it is installed.</summary>
    private bool UseAstrometry => _solveField != null && (_preferAstrometry || _astap == null);

    public string Engine => UseAstrometry ? "astrometry.net" : _astap != null ? "ASTAP" : "aucun";
    public bool Available => _astap != null || _solveField != null;

    public async Task<SolveResult> SolveAsync(byte[] imageData, string format, SolveHint? hint, CancellationToken token = default)
    {
        if (!Available) return SolveResult.Fail("aucun", "Aucun solveur installé (ASTAP ou astrometry.net).");
        var ext = format.StartsWith('.') ? format : "." + format;
        var dir = Path.Combine(Path.GetTempPath(), "astrohub-solve", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, "frame" + (ext.Length > 1 ? ext : ".fits"));
        try
        {
            await File.WriteAllBytesAsync(file, imageData, token);
            return UseAstrometry ? await SolveWithAstrometryAsync(file, hint, token) : await SolveWithAstapAsync(file, hint, token);
        }
        catch (Exception ex) { return SolveResult.Fail(Engine, ex.Message); }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    // ---- ASTAP: writes a <basename>.ini next to the image with CRVAL1/2, CROTA2, CDELT1/2 ----
    private async Task<SolveResult> SolveWithAstapAsync(string file, SolveHint? hint, CancellationToken token)
    {
        var sw = Stopwatch.StartNew();
        var args = new List<string> { "-f", file, "-wcs", "-z", "0" };
        if (hint?.FovDegrees is { } fov && fov > 0) { args.Add("-fov"); args.Add(fov.ToString("0.###", CultureInfo.InvariantCulture)); }
        if (hint is { RaHours: { } ra, DecDegrees: { } dec })
        {
            args.Add("-ra"); args.Add(ra.ToString("0.#####", CultureInfo.InvariantCulture));
            args.Add("-spd"); args.Add((dec + 90).ToString("0.#####", CultureInfo.InvariantCulture));
            args.Add("-r"); args.Add("15");
        }
        else { args.Add("-r"); args.Add("180"); }
        var (code, _, stderr) = await RunAsync(_astap!, args, TimeSpan.FromMinutes(2), token);
        var ini = Path.ChangeExtension(file, ".ini");
        if (!File.Exists(ini)) return SolveResult.Fail("ASTAP", $"ASTAP n'a pas produit de résultat (code {code}). {stderr}".Trim(), sw.Elapsed.TotalSeconds);
        var kv = ParseIni(await File.ReadAllLinesAsync(ini, token));
        if (!kv.TryGetValue("PLTSOLVD", out var solved) || !solved.StartsWith('T'))
            return SolveResult.Fail("ASTAP", kv.GetValueOrDefault("WARNING", "Résolution échouée (champ non reconnu)."), sw.Elapsed.TotalSeconds);
        double raDeg = D(kv, "CRVAL1"), decDeg = D(kv, "CRVAL2");
        double cdelt = Math.Abs(D(kv, "CDELT2", 0));
        double scale = cdelt * 3600;
        var (w, h) = FitsDimensions(file);
        return new SolveResult(true, raDeg / 15.0, decDeg, Norm360(D(kv, "CROTA2", 0)), scale,
            cdelt * w, cdelt * h, "ASTAP", sw.Elapsed.TotalSeconds);
    }

    // ---- astrometry.net: solve-field; read the .wcs centre via wcsinfo when available ----
    private async Task<SolveResult> SolveWithAstrometryAsync(string file, SolveHint? hint, CancellationToken token)
    {
        var sw = Stopwatch.StartNew();
        var dir = Path.GetDirectoryName(file)!;
        // Fast, headless settings for a Raspberry Pi: no plots, downsample, CPU cap, centre at image centre.
        var args = new List<string> { "--overwrite", "--no-plots", "--downsample", "2", "--cpulimit", "90", "--crpix-center", "--dir", dir, "-D", dir, file };
        if (hint is { RaHours: { } ra, DecDegrees: { } dec }) { args.Add("--ra"); args.Add((ra * 15).ToString("0.####", CultureInfo.InvariantCulture)); args.Add("--dec"); args.Add(dec.ToString("0.####", CultureInfo.InvariantCulture)); args.Add("--radius"); args.Add("15"); }
        if (hint?.PixelScaleArcsec is { } ps && ps > 0) { args.Add("--scale-units"); args.Add("arcsecperpix"); args.Add("--scale-low"); args.Add((ps * 0.8).ToString("0.###", CultureInfo.InvariantCulture)); args.Add("--scale-high"); args.Add((ps * 1.2).ToString("0.###", CultureInfo.InvariantCulture)); }
        var (code, _, stderr) = await RunAsync(_solveField!, args, TimeSpan.FromMinutes(3), token);
        var wcs = Path.ChangeExtension(file, ".wcs");
        if (!File.Exists(wcs)) return SolveResult.Fail("astrometry.net", $"Résolution échouée (code {code}). {stderr}".Trim(), sw.Elapsed.TotalSeconds);
        var wcsinfo = Which("wcsinfo");
        if (wcsinfo == null) return new SolveResult(true, 0, 0, 0, 0, 0, 0, "astrometry.net", sw.Elapsed.TotalSeconds, "Résolu, mais wcsinfo absent pour lire le centre.");
        var (_, outp, _) = await RunAsync(wcsinfo, new[] { wcs }, TimeSpan.FromSeconds(30), token);
        var kv = ParseWcsinfo(outp);
        return new SolveResult(true, D(kv, "ra_center") / 15.0, D(kv, "dec_center"), Norm360(D(kv, "orientation", 0)),
            D(kv, "pixscale", 0), D(kv, "fieldw", 0) / 60, D(kv, "fieldh", 0) / 60, "astrometry.net", sw.Elapsed.TotalSeconds);
    }

    // ---- helpers ----
    private static Dictionary<string, string> ParseIni(IEnumerable<string> lines)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines) { var i = l.IndexOf('='); if (i > 0) d[l[..i].Trim()] = l[(i + 1)..].Trim(); }
        return d;
    }
    private static Dictionary<string, string> ParseWcsinfo(string text)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in text.Split('\n')) { var p = l.Split(' ', 2); if (p.Length == 2) d[p[0].Trim()] = p[1].Trim(); }
        return d;
    }
    private static double D(Dictionary<string, string> d, string k, double fallback = double.NaN) =>
        d.TryGetValue(k, out var v) && double.TryParse(v, NumberStyles.Any, CultureInfo.InvariantCulture, out var x) ? x : fallback;
    private static double Norm360(double a) => ((a % 360) + 360) % 360;

    private static (int W, int H) FitsDimensions(string file)
    {
        try
        {
            using var fs = File.OpenRead(file);
            var card = new byte[80]; int w = 0, h = 0;
            for (var i = 0; i < 200 && fs.Read(card, 0, 80) == 80; i++)
            {
                var s = System.Text.Encoding.ASCII.GetString(card);
                if (s.StartsWith("NAXIS1")) int.TryParse(s.Split('=')[1].Split('/')[0].Trim(), out w);
                else if (s.StartsWith("NAXIS2")) int.TryParse(s.Split('=')[1].Split('/')[0].Trim(), out h);
                else if (s.StartsWith("END     ")) break;
            }
            return (w, h);
        }
        catch { return (0, 0); }
    }

    private static async Task<(int Code, string Out, string Err)> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken token)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException($"Impossible de lancer {exe}");
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        cts.CancelAfter(timeout);
        var outTask = p.StandardOutput.ReadToEndAsync(cts.Token);
        var errTask = p.StandardError.ReadToEndAsync(cts.Token);
        try { await p.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw new TimeoutException($"{Path.GetFileName(exe)} a dépassé le délai."); }
        return (p.ExitCode, await outTask, await errTask);
    }

    private static string? Which(string name)
    {
        var exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var full = Path.Combine(dir.Trim(), exe);
            if (File.Exists(full)) return full;
        }
        // common fixed locations on a Pi / Linux
        foreach (var c in new[] { "/usr/bin/" + exe, "/usr/local/bin/" + exe, "/opt/astap/" + exe })
            if (File.Exists(c)) return c;
        return null;
    }
}
