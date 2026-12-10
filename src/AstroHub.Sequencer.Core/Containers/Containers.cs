// Licensed under the Mozilla Public License 2.0.
using System.Text.Json.Serialization;
using AstroHub.Sequencer.Conditions;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;
using AstroHub.Sequencer.Strategies;

namespace AstroHub.Sequencer.Containers;

public abstract class SequenceContainer : SequenceItem, ISequenceContainer
{
    private readonly List<ISequenceItem> _items = new();
    private readonly List<ISequenceCondition> _conditions = new();
    private readonly List<ISequenceTrigger> _triggers = new();

    protected SequenceContainer(IExecutionStrategy strategy) => Strategy = strategy;

    [JsonIgnore] public IReadOnlyList<ISequenceItem> Items => _items;
    [JsonIgnore] public IReadOnlyList<ISequenceCondition> Conditions => _conditions;
    [JsonIgnore] public IReadOnlyList<ISequenceTrigger> Triggers => _triggers;
    [JsonIgnore] public IExecutionStrategy Strategy { get; }

    public void Add(ISequenceItem item) { _items.Add(item); item.AttachTo(this); }
    public void Add(ISequenceCondition condition) { _conditions.Add(condition); condition.AttachTo(this); }
    public void Add(ISequenceTrigger trigger) { _triggers.Add(trigger); trigger.AttachTo(this); }

    public bool Remove(ISequenceEntity entity)
    {
        var removed = entity switch
        {
            ISequenceItem i => _items.Remove(i),
            ISequenceCondition c => _conditions.Remove(c),
            ISequenceTrigger t => _triggers.Remove(t),
            _ => false,
        };
        if (removed) entity.AttachTo(null);
        return removed;
    }

    /// <summary>All entities below this container, depth first.</summary>
    public IEnumerable<ISequenceEntity> Descendants()
    {
        foreach (var c in _conditions) yield return c;
        foreach (var t in _triggers) yield return t;
        foreach (var i in _items)
        {
            yield return i;
            if (i is SequenceContainer sc)
                foreach (var d in sc.Descendants()) yield return d;
        }
    }

    protected override Task ExecuteAsync(ISequenceContext context, CancellationToken token) =>
        Strategy.ExecuteAsync(this, context, token);

    public override void ResetProgress()
    {
        base.ResetProgress();
        foreach (var i in _items) i.ResetProgress();
        foreach (var c in _conditions) c.ResetProgress();
    }

    public override IReadOnlyList<string> Validate(ISequenceContext context) => Array.Empty<string>();
}

[SequenceEntity("Core.Sequential", "Bloc séquentiel", Category = "Blocs")]
public sealed class SequentialContainer() : SequenceContainer(new SequentialStrategy())
{
    /// <summary>Total planned duration (loops counted with their full iteration count).</summary>
    public override TimeSpan GetEstimatedDuration()
    {
        var pass = Items.Where(i => i.Enabled).Aggregate(TimeSpan.Zero, (acc, i) => acc + i.GetEstimatedDuration());
        var loops = Conditions.OfType<LoopCondition>().Select(l => Math.Max(0, l.Iterations)).DefaultIfEmpty(1).Min();
        return pass * loops;
    }
}

[SequenceEntity("Core.Parallel", "Bloc parallèle", Category = "Blocs",
    Description = "Runs all items at the same time (e.g. guiding + slit camera + main camera). Conditions are ignored.")]
public sealed class ParallelContainer() : SequenceContainer(new ParallelStrategy())
{
    public override TimeSpan GetEstimatedDuration() =>
        Items.Where(i => i.Enabled).Select(i => i.GetEstimatedDuration()).DefaultIfEmpty(TimeSpan.Zero).Max();
}

/// <summary>A target (deep-sky object, star for spectroscopy...). Children inherit its coordinates.</summary>
[SequenceEntity("Core.Target", "Cible", Category = "Blocs")]
public sealed class TargetContainer() : SequenceContainer(new SequentialStrategy())
{
    public string TargetName { get; set; } = "";
    [Parameter(Unit = "h", Min = 0, Max = 24, Description = "Right ascension (J2000)")]
    public double RaHours { get; set; }
    [Parameter(Unit = "deg", Min = -90, Max = 90, Description = "Declination (J2000)")]
    public double DecDegrees { get; set; }
    [Parameter(Unit = "deg", Min = 0, Max = 360, Description = "Position angle (rotator / slit orientation)")]
    public double PositionAngle { get; set; }

    public override TimeSpan GetEstimatedDuration() =>
        Items.Where(i => i.Enabled).Aggregate(TimeSpan.Zero, (acc, i) => acc + i.GetEstimatedDuration());

    public override IReadOnlyList<string> Validate(ISequenceContext context)
    {
        var errors = new List<string>();
        if (RaHours is < 0 or >= 24) errors.Add("RA must be in [0, 24) hours");
        if (DecDegrees is < -90 or > 90) errors.Add("Dec must be in [-90, 90] degrees");
        return errors;
    }
}
