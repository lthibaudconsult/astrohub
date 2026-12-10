// Licensed under the Mozilla Public License 2.0.
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Sequencer.Strategies;

/// <summary>
/// Runs items one after the other. Before each item, the conditions of the container and of all
/// its ancestors must hold (so "loop until dawn" on a target also stops inner loops), and the
/// triggers of the container and its ancestors get a chance to run. With no condition the
/// container runs once; with conditions it loops while they hold.
/// </summary>
public sealed class SequentialStrategy : IExecutionStrategy
{
    public async Task ExecuteAsync(ISequenceContainer container, ISequenceContext context, CancellationToken token)
    {
        ISequenceItem? previous = null;
        while (true)
        {
            foreach (var item in container.Items.ToList())
            {
                token.ThrowIfCancellationRequested();
                if (item.Status is SequenceEntityStatus.Finished or SequenceEntityStatus.Skipped) continue;
                if (!ConditionsHold(container, previous, item)) return;

                await RunTriggersAsync(container, previous, item, context, token);
                try
                {
                    await item.RunAsync(context, token);
                }
                catch (SkipContainerException ex) when (ReferenceEquals(ex.SourceItem, item) || !(item is ISequenceContainer))
                {
                    SkipRemaining(container, item);
                    return;
                }
                previous = item;
            }

            if (container.Conditions.Count == 0 || container.Items.Count == 0) return;
            foreach (var c in container.Conditions) c.OnPassCompleted();
            if (!ConditionsHold(container, previous, null)) return;
            foreach (var i in container.Items) i.ResetProgress();
        }
    }

    internal static bool ConditionsHold(ISequenceContainer container, ISequenceItem? previous, ISequenceItem? next)
    {
        for (ISequenceContainer? c = container; c != null; c = c.Parent)
            foreach (var condition in c.Conditions)
                if (!condition.Check(previous, next)) return false;
        return true;
    }

    internal static async Task RunTriggersAsync(ISequenceContainer container, ISequenceItem? previous, ISequenceItem? next,
        ISequenceContext context, CancellationToken token)
    {
        for (ISequenceContainer? c = container; c != null; c = c.Parent)
            foreach (var trigger in c.Triggers.ToList())
                if (trigger.ShouldTrigger(previous, next))
                    await trigger.RunAsync(container, context, token);
    }

    private static void SkipRemaining(ISequenceContainer container, ISequenceItem failed)
    {
        var after = false;
        foreach (var i in container.Items)
        {
            if (after && i.Status == SequenceEntityStatus.Created) i.Skip();
            if (ReferenceEquals(i, failed)) after = true;
        }
    }
}

/// <summary>
/// Runs all items concurrently. If one aborts the sequence or asks to skip the container,
/// the siblings are cancelled. Conditions are not evaluated (run-once semantics).
/// </summary>
public sealed class ParallelStrategy : IExecutionStrategy
{
    public async Task ExecuteAsync(ISequenceContainer container, ISequenceContext context, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token);
        Exception? firstFatal = null;

        var tasks = container.Items.Select(async item =>
        {
            try
            {
                await item.RunAsync(context, linked.Token);
            }
            catch (Exception ex) when (ex is SequenceAbortedException or SkipContainerException)
            {
                Interlocked.CompareExchange(ref firstFatal, ex, null);
                linked.Cancel();
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested && !token.IsCancellationRequested)
            {
                // cancelled because a sibling failed
            }
        }).ToList();

        await Task.WhenAll(tasks);
        token.ThrowIfCancellationRequested();
        switch (firstFatal)
        {
            case SequenceAbortedException abort: throw abort;
            case SkipContainerException:
                foreach (var i in container.Items.Where(i => i.Status == SequenceEntityStatus.Created)) i.Skip();
                break;
        }
    }
}
