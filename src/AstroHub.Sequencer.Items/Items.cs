// Licensed under the Mozilla Public License 2.0.
using System.Text.Json.Serialization;
using AstroHub.Equipment;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Sequencer.Items;

[SequenceEntity("Items.TakeExposure", "Prendre des poses", Category = "Caméra",
    Description = "Takes N exposures with the camera playing the given role and saves them.")]
public sealed class TakeExposure : SequenceItem
{
    public override TimeSpan GetEstimatedDuration() => TimeSpan.FromSeconds(ExposureSeconds * Count);
    public DeviceRole Role { get; set; } = DeviceRole.Main;
    [Parameter(Unit = "s", Min = 0)] public double ExposureSeconds { get; set; } = 60;
    [Parameter(Min = 1)] public int Count { get; set; } = 1;
    [Parameter(Min = 0)] public int? Gain { get; set; }
    [Parameter(Min = 1, Max = 4)] public int Binning { get; set; } = 1;
    /// <summary>LIGHT, DARK, FLAT, BIAS, CALIB (lamp spectrum)...</summary>
    public string ImageType { get; set; } = "LIGHT";
    /// <summary>Filter name to select first (empty = keep the current filter).</summary>
    public string? Filter { get; set; }
    /// <summary>Poses terminées (enregistrées) dans le passage courant ; remis à 0 par <see cref="ResetProgress"/>.</summary>
    [JsonIgnore] public int Completed { get; private set; }
    /// <summary>Poses enregistrées depuis le début de l'exécution, tous passages de boucle confondus.</summary>
    [JsonIgnore] public int RunCompleted { get; private set; }

    public override void Initialize(ISequenceContext context)
    {
        base.Initialize(context);
        Completed = 0;
        RunCompleted = 0;
    }

    public override void ResetProgress()
    {
        base.ResetProgress();
        Completed = 0;
    }

    public override IReadOnlyList<string> Validate(ISequenceContext context)
    {
        var errors = new List<string>();
        if (ExposureSeconds < 0) errors.Add("exposure must be >= 0 s");
        if (Count < 1) errors.Add("count must be >= 1");
        var equipment = context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry;
        if (equipment?.GetCamera(Role) == null) errors.Add($"no camera assigned to role {Role}");
        if (!string.IsNullOrWhiteSpace(Filter) && equipment?.FilterWheel == null) errors.Add($"filter {Filter} requested but no filter wheel connected");
        return errors;
    }

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var equipment = context.GetRequiredService<IEquipmentRegistry>();
        var camera = equipment.GetCamera(Role)!;
        var store = context.GetRequiredService<IImageStore>();
        if (!string.IsNullOrWhiteSpace(Filter)) await SwitchFilter.SelectAsync(equipment, Filter!, token);
        var target = FindAncestor<TargetContainer>()?.TargetName ?? "untitled";
        Completed = 0;
        for (var i = 1; i <= Count; i++)
        {
            token.ThrowIfCancellationRequested();
            Report(context, SequenceEntityStatus.Running, MessageCodes.ItemExposing, $"{i}/{Count}: exposing {ExposureSeconds:0.###} s",
                ("i", i), ("count", Count), ("seconds", ExposureSeconds));
            var frame = await camera.ExposeAsync(new ExposureRequest(ExposureSeconds, Gain, Binning: Binning, FrameType: ImageType), token);
            var path = await store.SaveAsync(frame, new ImageMetadata(target, Role, string.IsNullOrWhiteSpace(Filter) ? ImageType : $"{ImageType}_{Filter}", i,
                string.IsNullOrWhiteSpace(Filter) ? null : Filter, Gain), token);
            Completed = i;
            RunCompleted++;
            Report(context, SequenceEntityStatus.Running, MessageCodes.ItemSaved, $"{i}/{Count} saved: {path} ({frame.Data.Length} bytes)",
                ("i", i), ("count", Count), ("path", path));
        }
    }
}

[SequenceEntity("Items.SlewToTarget", "GoTo vers la cible", Category = "Monture",
    Description = "Slews to the coordinates of the enclosing target, or to explicit coordinates.")]
public sealed class SlewToTarget : SequenceItem
{
    /// <summary>When true, uses the nearest TargetContainer's coordinates.</summary>
    public bool InheritFromTarget { get; set; } = true;
    [Parameter(Unit = "h", Min = 0, Max = 24)] public double RaHours { get; set; }
    [Parameter(Unit = "deg", Min = -90, Max = 90)] public double DecDegrees { get; set; }

    public override TimeSpan GetEstimatedDuration() => TimeSpan.FromSeconds(60);

    private EquatorialCoordinates? Resolve()
    {
        if (!InheritFromTarget) return new EquatorialCoordinates(RaHours, DecDegrees);
        return FindAncestor<TargetContainer>() is { } t ? new EquatorialCoordinates(t.RaHours, t.DecDegrees) : null;
    }

    public override IReadOnlyList<string> Validate(ISequenceContext context)
    {
        var errors = new List<string>();
        if (Resolve() == null) errors.Add("no target coordinates (place it inside a Target or disable inheritance)");
        if ((context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry)?.Mount == null) errors.Add("no mount connected");
        return errors;
    }

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var target = Resolve()!;
        await context.GetRequiredService<IEquipmentRegistry>().Mount!.SlewAsync(target, token);
        Report(context, SequenceEntityStatus.Running, MessageCodes.ItemArrived, $"arrived at {target}", ("target", target.ToString()));
    }
}

[SequenceEntity("Items.Wait", "Attendre", Category = "Utilitaires")]
public sealed class WaitForTimeSpan : SequenceItem
{
    [Parameter(Unit = "s", Min = 0)] public double Seconds { get; set; } = 10;
    public override TimeSpan GetEstimatedDuration() => TimeSpan.FromSeconds(Seconds);
    protected override Task ExecuteAsync(ISequenceContext context, CancellationToken token) =>
        Task.Delay(TimeSpan.FromSeconds(Seconds), context.Time, token);
}
