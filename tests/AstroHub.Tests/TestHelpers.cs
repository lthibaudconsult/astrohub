using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Tests;

/// <summary>Records its execution in a shared log; can fail a number of times or wait.</summary>
[SequenceEntity("Test.Recording", "Recording item")]
public sealed class RecordingItem : SequenceItem
{
    public static readonly AsyncLocal<List<string>> Log = new();
    public int FailuresBeforeSuccess { get; set; }
    public bool AlwaysFail { get; set; }
    public int DelayMs { get; set; }
    private int _failures;

    public RecordingItem() { }
    public RecordingItem(string name) => Name = name;

    public override void ResetProgress() { base.ResetProgress(); }

    protected override async Task ExecuteAsync(ISequenceContext context, CancellationToken token)
    {
        if (DelayMs > 0) await Task.Delay(DelayMs, token);
        lock (Log.Value!) Log.Value!.Add(Name);
        if (AlwaysFail || _failures++ < FailuresBeforeSuccess) throw new InvalidOperationException($"{Name} failed");
    }
}

/// <summary>Counts how many times an item ran; stops after N checks.</summary>
[SequenceEntity("Test.CountdownCondition", "Countdown")]
public sealed class CountdownCondition : SequenceCondition
{
    public int Remaining { get; set; }
    public override bool Check(ISequenceItem? previousItem, ISequenceItem? nextItem) => nextItem == null || Remaining-- > 0;
}

/// <summary>Fires after every N completed items.</summary>
[SequenceEntity("Test.EveryNTrigger", "Every N items")]
public sealed class EveryNTrigger : SequenceTrigger
{
    public int N { get; set; } = 2;
    private int _seen;
    public override bool ShouldTrigger(ISequenceItem? previousItem, ISequenceItem? nextItem)
    {
        if (previousItem == null) return false;
        return ++_seen % N == 0;
    }
    protected override Task ExecuteAsync(ISequenceContainer context, ISequenceContext sequenceContext, CancellationToken token)
    {
        lock (RecordingItem.Log.Value!) RecordingItem.Log.Value!.Add("TRIGGER");
        return Task.CompletedTask;
    }
}

public static class Ctx
{
    public static SequenceContext Create(IServiceProvider? services = null, SequenceEventHub? hub = null)
    {
        RecordingItem.Log.Value = new List<string>();
        return new SequenceContext(services ?? new SimpleServiceProvider(), hub ?? new SequenceEventHub());
    }
}
