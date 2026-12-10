// Licensed under the Mozilla Public License 2.0.
using System.Text.Json.Serialization;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Sequencer.Entities;

/// <summary>Registers an entity type under a stable name used in sequence files and in the client catalog.</summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class SequenceEntityAttribute(string typeName, string displayName) : Attribute
{
    public string TypeName { get; } = typeName;
    public string DisplayName { get; } = displayName;
    public string? Category { get; init; }
    public string? Description { get; init; }
}

/// <summary>Describes an editable parameter for the client's generic editor.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ParameterAttribute : Attribute
{
    public string? Unit { get; init; }
    public double Min { get; init; } = double.NaN;
    public double Max { get; init; } = double.NaN;
    public string? Description { get; init; }
}

public abstract class SequenceEntity : ISequenceEntity
{
    protected SequenceEntity() => Name = GetType().Name;

    [JsonIgnore] public Guid Id { get; private set; } = Guid.NewGuid();
    public string Name { get; set; }
    [JsonIgnore] public ISequenceContainer? Parent { get; private set; }
    [JsonIgnore] public SequenceEntityStatus Status { get; protected set; } = SequenceEntityStatus.Created;

    public virtual void AttachTo(ISequenceContainer? parent) => Parent = parent;

    /// <summary>Called once by the sequencer before the run (bind services, reset clocks...).</summary>
    public virtual void Initialize(ISequenceContext context) { }

    /// <summary>Called once by the sequencer after the run, even on failure.</summary>
    public virtual void Teardown() { }

    protected void SetStatus(ISequenceContext context, SequenceEntityStatus status, string? message = null,
        string? code = null, IReadOnlyDictionary<string, object?>? args = null)
    {
        Status = status;
        context.Events.Publish(new SequenceEvent(context.Time.GetUtcNow(), Id, GetType().Name, Name, status, message, code, args));
    }

    /// <summary>
    /// Publie un message à code (traduit côté serveur et client). <paramref name="fallback"/> est le texte anglais
    /// utilisé quand aucun dictionnaire n'est disponible.
    /// </summary>
    protected void Report(ISequenceContext context, SequenceEntityStatus status, string code, string fallback,
        params (string Key, object? Value)[] args) =>
        context.Events.Publish(new SequenceEvent(context.Time.GetUtcNow(), Id, GetType().Name, Name, status, fallback, code,
            args.Length == 0 ? null : args.ToDictionary(a => a.Key, a => a.Value)));

    protected static Dictionary<string, object?> Args(params (string Key, object? Value)[] args) =>
        args.ToDictionary(a => a.Key, a => a.Value);

    /// <summary>Walks up the tree to find the nearest ancestor of a given type (e.g. the target container).</summary>
    public T? FindAncestor<T>() where T : class
    {
        for (var p = Parent; p != null; p = p.Parent)
            if (p is T t) return t;
        return null;
    }
}

/// <summary>Base class for executable items: attempts, error behaviour and status reporting.</summary>
public abstract class SequenceItem : SequenceEntity, ISequenceItem, IValidatable
{
    public int Attempts { get; set; } = 1;
    public ErrorBehavior ErrorBehavior { get; set; } = ErrorBehavior.ContinueOnError;
    public bool Enabled { get; set; } = true;

    /// <summary>The actual work. Throw to signal failure; honour the token.</summary>
    protected abstract Task ExecuteAsync(ISequenceContext context, CancellationToken token);

    public virtual TimeSpan GetEstimatedDuration() => TimeSpan.Zero;
    public virtual IReadOnlyList<string> Validate(ISequenceContext context) => Array.Empty<string>();

    public virtual void ResetProgress() { if (Status != SequenceEntityStatus.Disabled) Status = SequenceEntityStatus.Created; }
    public void Skip() => Status = SequenceEntityStatus.Skipped;

    public async Task RunAsync(ISequenceContext context, CancellationToken token)
    {
        if (!Enabled) { SetStatus(context, SequenceEntityStatus.Disabled); return; }
        if (Status is SequenceEntityStatus.Finished or SequenceEntityStatus.Skipped) return;

        var problems = Validate(context);
        if (problems.Count > 0)
        {
            await FailAsync(context, new InvalidOperationException(string.Join("; ", problems)));
            return;
        }

        Exception? last = null;
        var attempts = Math.Max(1, Attempts);
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            if (attempts > 1)
                SetStatus(context, SequenceEntityStatus.Running, $"attempt {attempt}/{attempts}",
                    MessageCodes.ItemAttempt, Args(("attempt", attempt), ("attempts", attempts)));
            else SetStatus(context, SequenceEntityStatus.Running);
            try
            {
                await ExecuteAsync(context, token);
                SetStatus(context, SequenceEntityStatus.Finished);
                return;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                SetStatus(context, SequenceEntityStatus.Created, "cancelled", MessageCodes.ItemCancelled);
                throw;
            }
            catch (SequenceAbortedException) { throw; }
            catch (SkipContainerException) when (this is ISequenceContainer) { throw; }
            catch (Exception ex)
            {
                last = ex;
                Report(context, SequenceEntityStatus.Running, MessageCodes.ItemAttemptFailed, $"attempt {attempt}/{attempts} failed: {ex.Message}",
                    ("attempt", attempt), ("attempts", attempts), ("error", ex.Message));
            }
        }
        await FailAsync(context, last!);
    }

    private Task FailAsync(ISequenceContext context, Exception error)
    {
        SetStatus(context, SequenceEntityStatus.Failed, error.Message, MessageCodes.ItemFailed, Args(("error", error.Message)));
        return ErrorBehavior switch
        {
            ErrorBehavior.AbortOnError => throw new SequenceAbortedException($"'{Name}' failed: {error.Message}", error),
            ErrorBehavior.SkipContainerOnError => throw new SkipContainerException(this, error),
            _ => Task.CompletedTask,
        };
    }
}

public abstract class SequenceCondition : SequenceEntity, ISequenceCondition
{
    public abstract bool Check(ISequenceItem? previousItem, ISequenceItem? nextItem);
    public virtual void OnPassCompleted() { }
    public virtual void ResetProgress() { }
}

public abstract class SequenceTrigger : SequenceEntity, ISequenceTrigger
{
    public abstract bool ShouldTrigger(ISequenceItem? previousItem, ISequenceItem? nextItem);

    public async Task RunAsync(ISequenceContainer context, ISequenceContext sequenceContext, CancellationToken token)
    {
        SetStatus(sequenceContext, SequenceEntityStatus.Running);
        try
        {
            await ExecuteAsync(context, sequenceContext, token);
            SetStatus(sequenceContext, SequenceEntityStatus.Finished);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            // A failing trigger never kills the sequence; it is reported and the run continues.
            SetStatus(sequenceContext, SequenceEntityStatus.Failed, ex.Message);
        }
    }

    protected abstract Task ExecuteAsync(ISequenceContainer context, ISequenceContext sequenceContext, CancellationToken token);
}
