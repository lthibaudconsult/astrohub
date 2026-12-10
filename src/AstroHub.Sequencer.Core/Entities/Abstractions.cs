// Licensed under the Mozilla Public License 2.0.
// The entity model (items, containers, conditions, triggers, execution strategies) follows the
// conceptual design of N.I.N.A.'s Advanced Sequencer (https://nighttime-imaging.eu, MPL-2.0),
// re-implemented without any UI dependency so that it runs headless on Linux.

using AstroHub.Sequencer.Execution;

namespace AstroHub.Sequencer.Entities;

/// <summary>Lifecycle status of any sequence entity.</summary>
public enum SequenceEntityStatus { Created, Running, Finished, Failed, Skipped, Disabled }

/// <summary>What an item does after exhausting its attempts.</summary>
public enum ErrorBehavior
{
    /// <summary>Log the failure and continue with the next item.</summary>
    ContinueOnError,
    /// <summary>Stop the whole sequence.</summary>
    AbortOnError,
    /// <summary>Skip the remaining items of the enclosing container.</summary>
    SkipContainerOnError,
}

/// <summary>Anything that can live in a sequence tree.</summary>
public interface ISequenceEntity
{
    Guid Id { get; }
    string Name { get; set; }
    ISequenceContainer? Parent { get; }
    SequenceEntityStatus Status { get; }
    void AttachTo(ISequenceContainer? parent);
}

/// <summary>Entities that can report configuration problems before the sequence starts.</summary>
public interface IValidatable
{
    IReadOnlyList<string> Validate(ISequenceContext context);
}

/// <summary>An executable step (take exposures, slew, wait...). Containers are items too.</summary>
public interface ISequenceItem : ISequenceEntity
{
    int Attempts { get; set; }
    ErrorBehavior ErrorBehavior { get; set; }
    bool Enabled { get; set; }
    Task RunAsync(ISequenceContext context, CancellationToken token);
    TimeSpan GetEstimatedDuration();
    void ResetProgress();
    void Skip();
}

/// <summary>Decides whether a container loops again.</summary>
public interface ISequenceCondition : ISequenceEntity
{
    /// <summary>True while the container should keep running (checked before each item and each pass).</summary>
    bool Check(ISequenceItem? previousItem, ISequenceItem? nextItem);
    /// <summary>Called by the container at the end of each complete pass over its items.</summary>
    void OnPassCompleted();
    void ResetProgress();
}

/// <summary>An action interleaved between items when its rule fires (autofocus, dither, meridian flip...).</summary>
public interface ISequenceTrigger : ISequenceEntity
{
    bool ShouldTrigger(ISequenceItem? previousItem, ISequenceItem? nextItem);
    Task RunAsync(ISequenceContainer context, ISequenceContext sequenceContext, CancellationToken token);
}

/// <summary>A list of items plus the conditions and triggers that govern them.</summary>
public interface ISequenceContainer : ISequenceItem
{
    IReadOnlyList<ISequenceItem> Items { get; }
    IReadOnlyList<ISequenceCondition> Conditions { get; }
    IReadOnlyList<ISequenceTrigger> Triggers { get; }
    IExecutionStrategy Strategy { get; }
    void Add(ISequenceItem item);
    void Add(ISequenceCondition condition);
    void Add(ISequenceTrigger trigger);
    bool Remove(ISequenceEntity entity);
}

/// <summary>How a container runs its items (sequentially, in parallel...).</summary>
public interface IExecutionStrategy
{
    Task ExecuteAsync(ISequenceContainer container, ISequenceContext context, CancellationToken token);
}
