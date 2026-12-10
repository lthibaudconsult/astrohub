// Licensed under the Mozilla Public License 2.0.
using AstroHub.Equipment;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Sequencer.Items;

[SequenceEntity("Items.StartGuiding", "Démarrer le guidage", Category = "Guidage",
    Description = "Lance le guidage (PHD2 ou compatible), calibre si besoin et attend la stabilisation.")]
public sealed class StartGuiding : SequenceItem
{
    [Parameter(Unit = "px", Min = 0.1)] public double SettlePixels { get; set; } = 1.5;
    [Parameter(Unit = "s", Min = 1)] public double SettleTimeSeconds { get; set; } = 10;
    [Parameter(Unit = "s", Min = 5)] public double SettleTimeoutSeconds { get; set; } = 60;
    public bool Recalibrate { get; set; }

    public override TimeSpan GetEstimatedDuration() => TimeSpan.FromSeconds(SettleTimeSeconds + (Recalibrate ? 90 : 10));

    public override IReadOnlyList<string> Validate(ISequenceContext context) =>
        (context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry)?.Guider == null
            ? new[] { "no guider connected" } : Array.Empty<string>();

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var guider = context.GetRequiredService<IEquipmentRegistry>().Guider!;
        if (Recalibrate) Report(context, SequenceEntityStatus.Running, MessageCodes.ItemCalibrating, "calibrating, then guiding");
        else Report(context, SequenceEntityStatus.Running, MessageCodes.ItemGuiding, "guiding");
        await guider.StartGuidingAsync(new SettleSettings(SettlePixels, SettleTimeSeconds, SettleTimeoutSeconds), Recalibrate, token);
    }
}

[SequenceEntity("Items.StopGuiding", "Arrêter le guidage", Category = "Guidage")]
public sealed class StopGuiding : SequenceItem
{
    public override IReadOnlyList<string> Validate(ISequenceContext context) =>
        (context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry)?.Guider == null
            ? new[] { "no guider connected" } : Array.Empty<string>();

    protected override Task ExecuteAsync(ISequenceContext context, CancellationToken token) =>
        context.GetRequiredService<IEquipmentRegistry>().Guider!.StopGuidingAsync(token);
}

[SequenceEntity("Items.Dither", "Dither", Category = "Guidage",
    Description = "Décale la position de verrouillage du guidage entre les poses et attend la stabilisation.")]
public sealed class Dither : SequenceItem
{
    [Parameter(Unit = "px", Min = 0.1)] public double Pixels { get; set; } = 3;
    public bool RaOnly { get; set; }
    [Parameter(Unit = "px", Min = 0.1)] public double SettlePixels { get; set; } = 1.5;
    [Parameter(Unit = "s", Min = 1)] public double SettleTimeSeconds { get; set; } = 10;
    [Parameter(Unit = "s", Min = 5)] public double SettleTimeoutSeconds { get; set; } = 60;

    public override TimeSpan GetEstimatedDuration() => TimeSpan.FromSeconds(SettleTimeSeconds + 5);

    public override IReadOnlyList<string> Validate(ISequenceContext context) =>
        (context.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry)?.Guider == null
            ? new[] { "no guider connected" } : Array.Empty<string>();

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        var guider = context.GetRequiredService<IEquipmentRegistry>().Guider!;
        Report(context, SequenceEntityStatus.Running, MessageCodes.ItemDither, $"dither {Pixels} px", ("pixels", Pixels));
        await guider.DitherAsync(Pixels, RaOnly, new SettleSettings(SettlePixels, SettleTimeSeconds, SettleTimeoutSeconds), token);
    }
}

/// <summary>
/// Trigger: dithers every N exposures. Attach it to an acquisition container, like N.I.N.A.'s
/// "Dither after N exposures" trigger.
/// </summary>
[SequenceEntity("Triggers.DitherAfterN", "Dither toutes les N poses", Category = "Guidage")]
public sealed class DitherAfterExposures : SequenceTrigger
{
    [Parameter(Min = 1)] public int AfterExposures { get; set; } = 1;
    [Parameter(Unit = "px", Min = 0.1)] public double Pixels { get; set; } = 3;
    public bool RaOnly { get; set; }
    private int _count;

    public override bool ShouldTrigger(ISequenceItem? previousItem, ISequenceItem? nextItem)
    {
        if (previousItem is not TakeExposure) return false;
        return ++_count % AfterExposures == 0;
    }

    protected override async Task ExecuteAsync(ISequenceContainer context, ISequenceContext sequenceContext, CancellationToken token)
    {
        var guider = (sequenceContext.Services.GetService(typeof(IEquipmentRegistry)) as IEquipmentRegistry)?.Guider;
        if (guider == null || guider.State != GuiderState.Guiding) return; // nothing to dither against
        await guider.DitherAsync(Pixels, RaOnly, new SettleSettings(), token);
    }
}
