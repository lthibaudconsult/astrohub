// Licensed under the Mozilla Public License 2.0.
using AstroHub.Astronomy;
using AstroHub.Equipment;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Sequencer.Items;

[SequenceEntity("Items.PlateSolve", "Résoudre (plate solve)", Category = "Pointage",
    Description = "Prend une pose, résout la position du champ et, en option, synchronise la monture dessus.")]
public sealed class PlateSolve : SequenceItem
{
    public DeviceRole Role { get; set; } = DeviceRole.Main;
    [Parameter(Unit = "s", Min = 0.1)] public double Seconds { get; set; } = 3;
    public bool SyncMount { get; set; } = true;

    public override TimeSpan GetEstimatedDuration() => TimeSpan.FromSeconds(Seconds + 10);

    public override IReadOnlyList<string> Validate(ISequenceContext context)
    {
        var errors = new List<string>();
        var eq = context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry;
        if (eq?.GetCamera(Role) == null) errors.Add($"no camera assigned to role {Role}");
        if (context.Services.GetService(typeof(IPlateSolver)) is not IPlateSolver { Available: true }) errors.Add("no plate solver available");
        return errors;
    }

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var eq = context.GetRequiredService<IEquipmentRegistry>();
        var solver = context.GetRequiredService<IPlateSolver>();
        var result = await PlateSolveHelper.SolveAsync(eq, solver, Role, Seconds, token);
        if (!result.Success) throw new InvalidOperationException("Résolution échouée : " + result.Error);
        var ra = Astro.FmtRa(result.RaHours * 15);
        var dec = Astro.FmtDec(result.DecDegrees);
        Report(context, SequenceEntityStatus.Finished, MessageCodes.ItemSolved, $"{ra} {dec} · {result.PixelScaleArcsec:0.00}″/px",
            ("ra", ra), ("dec", dec), ("scale", Math.Round(result.PixelScaleArcsec, 2)));
        if (SyncMount && eq.Mount is { } mount)
            await mount.SyncAsync(new EquatorialCoordinates(result.RaHours, result.DecDegrees), token);
    }
}

[SequenceEntity("Items.CenterTarget", "Centrer la cible (auto-GoTo)", Category = "Pointage",
    Description = "Pointe la cible, puis résout / synchronise / repointe jusqu'à ce qu'elle soit centrée.")]
public sealed class CenterTarget : SequenceItem
{
    public bool InheritFromTarget { get; set; } = true;
    [Parameter(Unit = "h", Min = 0, Max = 24)] public double RaHours { get; set; }
    [Parameter(Unit = "deg", Min = -90, Max = 90)] public double DecDegrees { get; set; }
    public DeviceRole Role { get; set; } = DeviceRole.Main;
    [Parameter(Unit = "s", Min = 0.1)] public double Seconds { get; set; } = 3;
    [Parameter(Unit = "arcmin", Min = 0.1)] public double ToleranceArcmin { get; set; } = 1;
    [Parameter(Min = 1, Max = 20)] public int MaxIterations { get; set; } = 5;

    public override TimeSpan GetEstimatedDuration() => TimeSpan.FromSeconds(90);

    private EquatorialCoordinates? Resolve() =>
        !InheritFromTarget ? new EquatorialCoordinates(RaHours, DecDegrees)
        : FindAncestor<TargetContainer>() is { } t ? new EquatorialCoordinates(t.RaHours, t.DecDegrees) : null;

    public override IReadOnlyList<string> Validate(ISequenceContext context)
    {
        var errors = new List<string>();
        var eq = context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry;
        if (Resolve() == null) errors.Add("no target coordinates (place it inside a Target or disable inheritance)");
        if (eq?.Mount == null) errors.Add("no mount connected");
        if (eq?.GetCamera(Role) == null) errors.Add($"no camera assigned to role {Role}");
        if (context.Services.GetService(typeof(IPlateSolver)) is not IPlateSolver { Available: true }) errors.Add("no plate solver available");
        return errors;
    }

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var target = Resolve() ?? throw new InvalidOperationException("Aucune coordonnée de cible.");
        var eq = context.GetRequiredService<IEquipmentRegistry>();
        var solver = context.GetRequiredService<IPlateSolver>();
        var mount = eq.Mount!;
        await mount.SlewAsync(target, token);
        for (var i = 1; i <= MaxIterations; i++)
        {
            token.ThrowIfCancellationRequested();
            var result = await PlateSolveHelper.SolveAsync(eq, solver, Role, Seconds, token);
            if (!result.Success) throw new InvalidOperationException("Centrage : résolution échouée (" + result.Error + ")");
            var err = SkyMath.SeparationArcmin(result.RaHours, result.DecDegrees, target.RaHours, target.DecDegrees);
            Report(context, SequenceEntityStatus.Running, MessageCodes.ItemCenterIteration, $"iteration {i}: off by {err:0.0}′",
                ("i", i), ("arcmin", Math.Round(err, 1)));
            if (err <= ToleranceArcmin) return;
            await mount.SyncAsync(new EquatorialCoordinates(result.RaHours, result.DecDegrees), token);
            await mount.SlewAsync(target, token);
        }
        throw new InvalidOperationException($"Cible non centrée sous {ToleranceArcmin}′ en {MaxIterations} itérations.");
    }
}

internal static class PlateSolveHelper
{
    public static async Task<SolveResult> SolveAsync(IEquipmentRegistry eq, IPlateSolver solver, DeviceRole role, double seconds, CancellationToken token)
    {
        var camera = eq.GetCamera(role) ?? throw new InvalidOperationException($"Aucune caméra pour le rôle {role}.");
        var frame = await camera.ExposeAsync(new ExposureRequest(seconds), token);
        SolveHint? hint = null;
        if (eq.Mount is { IsConnected: true } m)
        {
            try { var p = await m.GetCoordinatesAsync(token); hint = new SolveHint(p.RaHours, p.DecDegrees); } catch { }
        }
        return await solver.SolveAsync(frame.Data, frame.Format, hint, token);
    }
}
