// Licensed under the Mozilla Public License 2.0.
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;

namespace AstroHub.Sequencer.Execution;

public enum SequenceOutcome { Completed, Aborted, Cancelled, InvalidSequence }

public sealed record SequenceRunResult(SequenceOutcome Outcome, IReadOnlyList<string> Problems, Exception? Error = null);

/// <summary>Entry point: validate the tree, initialize every entity, run the root, tear down.</summary>
public sealed class Sequencer
{
    public async Task<SequenceRunResult> RunAsync(SequenceContainer root, ISequenceContext context, CancellationToken token = default)
    {
        root.AttachTo(null);
        var entities = new List<ISequenceEntity> { root };
        entities.AddRange(root.Descendants());

        var problems = Validate(entities, context);
        if (problems.Count > 0) return new SequenceRunResult(SequenceOutcome.InvalidSequence, problems);

        root.ResetProgress();
        foreach (var e in entities.OfType<SequenceEntity>()) e.Initialize(context);
        try
        {
            await root.RunAsync(context, token);
            return new SequenceRunResult(SequenceOutcome.Completed, Array.Empty<string>());
        }
        catch (SequenceAbortedException ex)
        {
            return new SequenceRunResult(SequenceOutcome.Aborted, Array.Empty<string>(), ex);
        }
        catch (OperationCanceledException ex) when (token.IsCancellationRequested)
        {
            return new SequenceRunResult(SequenceOutcome.Cancelled, Array.Empty<string>(), ex);
        }
        finally
        {
            foreach (var e in entities.OfType<SequenceEntity>())
            {
                try { e.Teardown(); } catch { /* teardown must never mask the run result */ }
            }
        }
    }

    /// <summary>Validation of every entity, prefixed with its path for the UI.</summary>
    public static List<string> Validate(IEnumerable<ISequenceEntity> entities, ISequenceContext context)
    {
        var problems = new List<string>();
        foreach (var e in entities)
        {
            if (e is ISequenceItem { Enabled: false }) continue;
            if (e is IValidatable v)
                problems.AddRange(v.Validate(context).Select(p => $"{e.Name}: {p}"));
        }
        return problems;
    }
}
