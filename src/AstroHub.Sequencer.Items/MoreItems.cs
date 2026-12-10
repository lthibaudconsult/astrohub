// Licensed under the Mozilla Public License 2.0.
using AstroHub.Astronomy;
using AstroHub.Equipment;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Sequencer.Items;

[SequenceEntity("Items.SwitchFilter", "Changer de filtre", Category = "Roue à filtres")]
public sealed class SwitchFilter : SequenceItem
{
    public string Filter { get; set; } = "L";

    public override IReadOnlyList<string> Validate(ISequenceContext context)
    {
        var wheel = (context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry)?.FilterWheel;
        if (wheel == null) return new[] { "no filter wheel connected" };
        return wheel.FilterNames.Count > 0 && !wheel.FilterNames.Any(f => f.Equals(Filter, StringComparison.OrdinalIgnoreCase))
            ? new[] { $"filter '{Filter}' not in the wheel ({string.Join(", ", wheel.FilterNames)})" } : Array.Empty<string>();
    }

    protected override Task ExecuteAsync(ISequenceContext context, CancellationToken token) =>
        SelectAsync(context.GetRequiredService<IEquipmentRegistry>(), Filter, token);

    internal static async Task SelectAsync(IEquipmentRegistry equipment, string filter, CancellationToken token)
    {
        var wheel = equipment.FilterWheel ?? throw new InvalidOperationException("Aucune roue à filtres connectée.");
        var names = wheel.FilterNames;
        var index = -1;
        for (var i = 0; i < names.Count; i++) if (names[i].Equals(filter, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
        if (index < 0 && int.TryParse(filter, out var n)) index = n - 1;
        if (index < 0) throw new InvalidOperationException($"Filtre « {filter} » introuvable dans la roue.");
        if (wheel.CurrentSlot != index) await wheel.SelectAsync(index, token);
    }
}

[SequenceEntity("Items.CoolCamera", "Refroidir la caméra", Category = "Caméra")]
public sealed class CoolCamera : SequenceItem
{
    public DeviceRole Role { get; set; } = DeviceRole.Main;
    [Parameter(Unit = "°C", Min = -40, Max = 30)] public double TargetCelsius { get; set; } = -10;
    [Parameter(Unit = "min", Min = 0)] public double TimeoutMinutes { get; set; } = 20;
    [Parameter(Unit = "°C", Min = 0.1)] public double Tolerance { get; set; } = 1;

    public override TimeSpan GetEstimatedDuration() => TimeSpan.FromMinutes(5);

    public override IReadOnlyList<string> Validate(ISequenceContext context) =>
        (context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry)?.GetCamera(Role) is { } c
            ? (c.CanCool ? Array.Empty<string>() : new[] { $"camera {c.Name} cannot cool" })
            : new[] { $"no camera assigned to role {Role}" };

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var camera = context.GetRequiredService<IEquipmentRegistry>().GetCamera(Role)!;
        await camera.SetCoolingAsync(TargetCelsius, token);
        var deadline = context.Time.GetUtcNow().AddMinutes(TimeoutMinutes);
        while (camera.Temperature is { } t && Math.Abs(t - TargetCelsius) > Tolerance)
        {
            if (context.Time.GetUtcNow() > deadline) throw new TimeoutException($"{TargetCelsius} °C non atteint (actuel {t:0.0} °C)");
            Report(context, SequenceEntityStatus.Running, MessageCodes.ItemCooling, $"{t:0.0} °C → {TargetCelsius:0.0} °C",
                ("current", Math.Round(t, 1)), ("target", Math.Round(TargetCelsius, 1)));
            await Task.Delay(TimeSpan.FromSeconds(5), context.Time, token);
        }
    }
}

[SequenceEntity("Items.WarmCamera", "Arrêter le refroidissement", Category = "Caméra")]
public sealed class WarmCamera : SequenceItem
{
    public DeviceRole Role { get; set; } = DeviceRole.Main;
    protected override Task ExecuteAsync(ISequenceContext context, CancellationToken token) =>
        context.GetRequiredService<IEquipmentRegistry>().GetCamera(Role) is { } c ? c.SetCoolingAsync(null, token) : Task.CompletedTask;
}

[SequenceEntity("Items.ParkMount", "Parquer la monture", Category = "Monture")]
public sealed class ParkMount : SequenceItem
{
    public override IReadOnlyList<string> Validate(ISequenceContext context) =>
        (context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry)?.Mount == null ? new[] { "no mount connected" } : Array.Empty<string>();
    protected override Task ExecuteAsync(ISequenceContext context, CancellationToken token) =>
        context.GetRequiredService<IEquipmentRegistry>().Mount!.ParkAsync(token);
}

[SequenceEntity("Items.FlatPanel", "Panneau à flats", Category = "Panneau à flats",
    Description = "Allume ou éteint le panneau, règle sa luminosité, ouvre ou ferme son volet.")]
public sealed class FlatPanelControl : SequenceItem
{
    public bool LightOn { get; set; } = true;
    [Parameter(Min = 0, Max = 255)] public int? Brightness { get; set; } = 128;
    /// <summary>null = do not touch the cover.</summary>
    public bool? CoverOpen { get; set; } = false;

    public override IReadOnlyList<string> Validate(ISequenceContext context) =>
        (context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry)?.FlatPanel == null ? new[] { "no flat panel connected" } : Array.Empty<string>();

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var panel = context.GetRequiredService<IEquipmentRegistry>().FlatPanel!;
        if (CoverOpen is { } open && panel.HasCover) await panel.SetCoverAsync(open, token);
        await panel.SetLightAsync(LightOn, Brightness, token);
    }
}

[SequenceEntity("Items.WaitUntilTime", "Attendre une heure", Category = "Utilitaires")]
public sealed class WaitUntilTime : SequenceItem
{
    /// <summary>Local time "HH:mm"; if already past, waits until tomorrow only when it is more than 12 h ago.</summary>
    public string Time { get; set; } = "22:00";

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var now = context.Time.GetLocalNow();
        var tod = TimeOnly.ParseExact(Time, "HH:mm");
        var target = new DateTimeOffset(DateOnly.FromDateTime(now.DateTime).ToDateTime(tod), now.Offset);
        if (target < now.AddHours(-12)) target = target.AddDays(1);
        if (target <= now) return;
        Report(context, SequenceEntityStatus.Running, MessageCodes.ItemWaitUntil, $"waiting until {Time}", ("time", Time));
        await Task.Delay(target - now, context.Time, token);
    }
}

/// <summary>Observer location registered as a service by the server.</summary>
public interface IObserverProvider { Observer Observer { get; } }
public sealed record StaticObserver(Observer Observer) : IObserverProvider;

[SequenceEntity("Items.WaitForAltitude", "Attendre que la cible monte", Category = "Utilitaires")]
public sealed class WaitForAltitude : SequenceItem
{
    [Parameter(Unit = "deg", Min = -10, Max = 90)] public double MinAltitude { get; set; } = 30;
    [Parameter(Unit = "h", Min = 0)] public double MaxWaitHours { get; set; } = 12;

    public override IReadOnlyList<string> Validate(ISequenceContext context)
    {
        var errors = new List<string>();
        if (FindAncestor<TargetContainer>() == null) errors.Add("must be inside a Target");
        if (context.Services.GetService(typeof(IObserverProvider)) == null) errors.Add("no observer location set");
        return errors;
    }

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var target = FindAncestor<TargetContainer>()!;
        var obs = context.GetRequiredService<IObserverProvider>().Observer;
        var deadline = context.Time.GetUtcNow().AddHours(MaxWaitHours);
        while (true)
        {
            var (ra, dec) = Astro.PrecessFromJ2000(target.RaHours * 15, target.DecDegrees, context.Time.GetUtcNow());
            var alt = Astro.ToHorizontal(ra, dec, obs, context.Time.GetUtcNow()).AltitudeDeg;
            if (alt >= MinAltitude) return;
            if (context.Time.GetUtcNow() > deadline) throw new TimeoutException($"{target.TargetName} n'atteint pas {MinAltitude}°");
            Report(context, SequenceEntityStatus.Running, MessageCodes.ItemWaitAltitude, $"{target.TargetName} at {alt:0.0}°, waiting for {MinAltitude}°",
                ("target", target.TargetName), ("alt", Math.Round(alt, 1)), ("min", MinAltitude));
            await Task.Delay(TimeSpan.FromSeconds(60), context.Time, token);
        }
    }
}

/// <summary>Guard: the target container runs only while its object is above a given altitude (never loops).</summary>
[SequenceEntity("Core.AltitudeAbove", "Tant que la cible est au-dessus de", Category = "Conditions")]
public sealed class AltitudeAboveCondition : SequenceCondition
{
    [Parameter(Unit = "deg", Min = -10, Max = 90)] public double MinAltitude { get; set; } = 30;
    private IObserverProvider? _observer;
    private TimeProvider _time = TimeProvider.System;

    public override void Initialize(ISequenceContext context)
    {
        _observer = context.Services.GetService(typeof(IObserverProvider)) as IObserverProvider;
        _time = context.Time;
    }

    public override bool Check(ISequenceItem? previousItem, ISequenceItem? nextItem)
    {
        if (nextItem == null) return false; // guard only: never makes the target loop
        var target = FindAncestor<TargetContainer>() ?? (Parent as TargetContainer);
        if (target == null || _observer == null) return true;
        var now = _time.GetUtcNow();
        var (ra, dec) = Astro.PrecessFromJ2000(target.RaHours * 15, target.DecDegrees, now);
        return Astro.ToHorizontal(ra, dec, _observer.Observer, now).AltitudeDeg >= MinAltitude;
    }
}
