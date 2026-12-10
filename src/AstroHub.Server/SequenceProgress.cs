// Licensed under the Mozilla Public License 2.0.
using System.Reflection;
using AstroHub.Sequencer.Conditions;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Items;

namespace AstroHub.Server;

/// <summary>Où en est la séquence : cible, étape et pose en cours, poses faites, temps restant, étape suivante.</summary>
public sealed record SequenceProgressInfo(string? Target, string? CurrentName, string? CurrentTypeName, int? FrameIndex, int? FrameCount,
    int FramesDone, int FramesTotal, double RemainingSeconds, DateTimeOffset? EstimatedEnd, string? NextName);

/// <summary>
/// Résumé de progression calculé à partir de l'arbre de la séquence.
/// Poses faites : compteurs cumulés des éléments de poses (une pose en échec n'est jamais comptée).
/// Temps restant : le séquenceur remet les éléments d'une boucle à zéro à chaque passage, les passages
/// restants sont donc déduits de la condition de boucle.
/// </summary>
public static class SequenceProgress
{
    private readonly record struct Tally(double Remaining, int Total, int Done);

    public static SequenceProgressInfo Compute(ISequenceContainer root, bool running, DateTimeOffset now)
    {
        var tally = Evaluate(root);
        var current = running ? FindRunningLeaf(root) : null;
        var remaining = Math.Max(0, tally.Remaining);

        string? target = null;
        int? frameIndex = null, frameCount = null;
        if (current is not null)
        {
            for (var p = current.Parent; p != null; p = p.Parent)
                if (p is TargetContainer t) { target = string.IsNullOrWhiteSpace(t.Name) ? t.TargetName : t.Name; break; }
            if (current is TakeExposure te) { frameCount = te.Count; frameIndex = Math.Min(te.Count, te.Completed + 1); }
        }

        return new SequenceProgressInfo(target, current?.Name, current is null ? null : TypeName(current), frameIndex, frameCount,
            Math.Min(tally.Done, tally.Total), tally.Total, remaining, running ? now.AddSeconds(remaining) : null,
            current is null ? null : NextName(current));
    }

    private static Tally Evaluate(ISequenceItem item)
    {
        if (!item.Enabled || item.Status == SequenceEntityStatus.Disabled) return default;
        if (item is ISequenceContainer c) return EvaluateContainer(c);

        var exposure = item as TakeExposure;
        var total = exposure?.Count ?? 0;
        var done = exposure?.RunCompleted ?? 0;
        var estimate = item.GetEstimatedDuration().TotalSeconds;
        var remaining = item.Status switch
        {
            SequenceEntityStatus.Created => estimate,
            SequenceEntityStatus.Running when exposure is not null => Math.Max(0, estimate - exposure.Completed * exposure.ExposureSeconds),
            SequenceEntityStatus.Running => estimate,
            _ => 0, // terminé, ignoré ou en échec
        };
        return new Tally(remaining, total, done);
    }

    private static Tally EvaluateContainer(ISequenceContainer c)
    {
        var children = c.Items.Where(i => i.Enabled).Select(Evaluate).ToList();
        var childDone = children.Sum(t => t.Done);

        if (c is ParallelContainer)
        {
            var remaining = c.Status switch
            {
                SequenceEntityStatus.Created => c.GetEstimatedDuration().TotalSeconds,
                SequenceEntityStatus.Running => children.Select(t => t.Remaining).DefaultIfEmpty(0).Max(),
                _ => 0,
            };
            return new Tally(remaining, children.Sum(t => t.Total), childDone);
        }

        var loop = c.Conditions.OfType<LoopCondition>().OrderBy(l => l.Iterations).FirstOrDefault();
        var passes = loop is null ? 1 : Math.Max(0, loop.Iterations);
        var donePasses = loop is null ? 0 : Math.Min(loop.CompletedIterations, passes);
        var passSeconds = c.Items.Where(i => i.Enabled).Sum(i => i.GetEstimatedDuration().TotalSeconds);
        var all = children.Sum(t => t.Total) * passes;

        var left = c.Status switch
        {
            SequenceEntityStatus.Created => passSeconds * passes,
            SequenceEntityStatus.Running when donePasses < passes =>
                children.Sum(t => t.Remaining) + Math.Max(0, passes - donePasses - 1) * passSeconds,
            _ => 0,
        };
        return new Tally(left, all, childDone);
    }

    private static ISequenceItem? FindRunningLeaf(ISequenceContainer container)
    {
        foreach (var item in container.Items)
        {
            if (!item.Enabled || item.Status != SequenceEntityStatus.Running) continue;
            if (item is ISequenceContainer inner) { if (FindRunningLeaf(inner) is { } leaf) return leaf; }
            else return item;
        }
        return null;
    }

    /// <summary>Prochaine étape à venir : élément suivant au même niveau, sinon début du passage suivant d'une boucle, sinon on remonte.</summary>
    private static string? NextName(ISequenceItem current)
    {
        for (ISequenceItem node = current; node.Parent is { } parent; node = parent)
        {
            var items = parent.Items;
            var index = -1;
            for (var i = 0; i < items.Count; i++) if (ReferenceEquals(items[i], node)) { index = i; break; }
            for (var i = index + 1; i < items.Count; i++)
                if (items[i].Enabled && items[i].Status == SequenceEntityStatus.Created) return items[i].Name;

            var loop = parent.Conditions.OfType<LoopCondition>().OrderBy(l => l.Iterations).FirstOrDefault();
            if (loop is not null && loop.CompletedIterations + 1 < loop.Iterations)
                if (items.FirstOrDefault(i => i.Enabled) is { } first) return first.Name;
        }
        return null;
    }

    private static string TypeName(ISequenceItem item) =>
        item.GetType().GetCustomAttribute<SequenceEntityAttribute>()?.TypeName ?? item.GetType().Name;
}
