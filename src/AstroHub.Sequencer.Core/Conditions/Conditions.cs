// Licensed under the Mozilla Public License 2.0.
using System.Text.Json.Serialization;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Sequencer.Conditions;

[SequenceEntity("Core.Loop", "Boucler N fois", Category = "Conditions")]
public sealed class LoopCondition : SequenceCondition
{
    [Parameter(Min = 1, Description = "Number of passes over the container's items")]
    public int Iterations { get; set; } = 1;
    [JsonIgnore] public int CompletedIterations { get; private set; }

    public override bool Check(ISequenceItem? previousItem, ISequenceItem? nextItem) => CompletedIterations < Iterations;
    public override void OnPassCompleted() => CompletedIterations++;
    public override void ResetProgress() => CompletedIterations = 0;
}

[SequenceEntity("Core.LoopForDuration", "Boucler pendant une durée", Category = "Conditions")]
public sealed class TimeSpanCondition : SequenceCondition
{
    [Parameter(Unit = "s", Min = 0)]
    public double DurationSeconds { get; set; } = 3600;
    private TimeProvider _time = TimeProvider.System;
    private DateTimeOffset? _start;

    public override void Initialize(ISequenceContext context) { _time = context.Time; _start = null; }

    public override bool Check(ISequenceItem? previousItem, ISequenceItem? nextItem)
    {
        _start ??= _time.GetUtcNow();
        return _time.GetUtcNow() - _start.Value < TimeSpan.FromSeconds(DurationSeconds);
    }

    public override void ResetProgress() => _start = null;
}

[SequenceEntity("Core.LoopUntilTime", "Boucler jusqu'à une heure", Category = "Conditions")]
public sealed class UntilTimeCondition : SequenceCondition
{
    /// <summary>Local time of day, "HH:mm". If already past when the run starts, it means tomorrow.</summary>
    public string Until { get; set; } = "05:00";
    private TimeProvider _time = TimeProvider.System;
    private DateTimeOffset? _deadline;

    public override void Initialize(ISequenceContext context) { _time = context.Time; _deadline = null; }

    public override bool Check(ISequenceItem? previousItem, ISequenceItem? nextItem)
    {
        var now = _time.GetLocalNow();
        if (_deadline == null)
        {
            var tod = TimeOnly.ParseExact(Until, "HH:mm");
            var candidate = new DateTimeOffset(DateOnly.FromDateTime(now.DateTime).ToDateTime(tod), now.Offset);
            _deadline = candidate <= now ? candidate.AddDays(1) : candidate;
        }
        return now < _deadline;
    }
}

/// <summary>
/// Guard: stops the container (and everything below it) at a time of day, but never makes it
/// loop. This is the ASIAIR "end time" semantic, unlike <see cref="UntilTimeCondition"/>.
/// </summary>
[SequenceEntity("Core.StopAtTime", "Arrêter à une heure", Category = "Conditions")]
public sealed class StopAtTimeCondition : SequenceCondition
{
    public string Until { get; set; } = "05:00";
    private TimeProvider _time = TimeProvider.System;
    private DateTimeOffset? _deadline;

    public override void Initialize(ISequenceContext context) { _time = context.Time; _deadline = null; }

    public override bool Check(ISequenceItem? previousItem, ISequenceItem? nextItem)
    {
        if (nextItem == null) return false; // end of pass: do not loop
        var now = _time.GetLocalNow();
        if (_deadline == null)
        {
            var tod = TimeOnly.ParseExact(Until, "HH:mm");
            var candidate = new DateTimeOffset(DateOnly.FromDateTime(now.DateTime).ToDateTime(tod), now.Offset);
            // A deadline more than 12 h in the past means "tomorrow" (e.g. 05:00 seen at 22:00).
            _deadline = candidate < now.AddHours(-12) ? candidate.AddDays(1) : candidate;
        }
        return now < _deadline;
    }
}
