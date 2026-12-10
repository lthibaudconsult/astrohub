// Licensed under the Mozilla Public License 2.0.
using AstroHub.Sequencer.Entities;

namespace AstroHub.Sequencer.Execution;

/// <summary>A state change of an entity, streamed to every connected client.</summary>
public sealed record SequenceEvent(
    DateTimeOffset Time,
    Guid EntityId,
    string EntityType,
    string EntityName,
    SequenceEntityStatus Status,
    string? Message = null,
    string? Code = null,
    IReadOnlyDictionary<string, object?>? Args = null);

public interface ISequenceEventSink
{
    void Publish(SequenceEvent evt);
}

/// <summary>Collects events in memory and forwards them to subscribers.</summary>
public sealed class SequenceEventHub : ISequenceEventSink
{
    private readonly List<SequenceEvent> _history = new();
    private readonly object _lock = new();
    public event Action<SequenceEvent>? Published;

    public IReadOnlyList<SequenceEvent> History { get { lock (_lock) return _history.ToList(); } }

    public void Publish(SequenceEvent evt)
    {
        lock (_lock) _history.Add(evt);
        Published?.Invoke(evt);
    }
}

/// <summary>Everything an entity may need at run time: services (equipment, file storage), clock, events.</summary>
public interface ISequenceContext
{
    IServiceProvider Services { get; }
    TimeProvider Time { get; }
    ISequenceEventSink Events { get; }
    T GetRequiredService<T>() where T : notnull;
}

public sealed class SequenceContext : ISequenceContext
{
    public SequenceContext(IServiceProvider services, ISequenceEventSink? events = null, TimeProvider? time = null)
    {
        Services = services;
        Events = events ?? new SequenceEventHub();
        Time = time ?? TimeProvider.System;
    }

    public IServiceProvider Services { get; }
    public TimeProvider Time { get; }
    public ISequenceEventSink Events { get; }

    public T GetRequiredService<T>() where T : notnull =>
        (T?)Services.GetService(typeof(T)) ?? throw new InvalidOperationException($"Service {typeof(T).Name} is not registered.");
}

/// <summary>Minimal service provider so the core has no DI package dependency.</summary>
public sealed class SimpleServiceProvider : IServiceProvider
{
    private readonly Dictionary<Type, object> _services = new();
    public SimpleServiceProvider Add<T>(T instance) where T : notnull { _services[typeof(T)] = instance; return this; }
    public object? GetService(Type serviceType) => _services.TryGetValue(serviceType, out var s) ? s : null;
}

/// <summary>Thrown by an item configured with <see cref="ErrorBehavior.AbortOnError"/>.</summary>
public sealed class SequenceAbortedException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Thrown by an item configured with <see cref="ErrorBehavior.SkipContainerOnError"/>; caught by its container.</summary>
public sealed class SkipContainerException(ISequenceItem source, Exception inner)
    : Exception($"'{source.Name}' failed, skipping the rest of its container.", inner)
{
    public ISequenceItem SourceItem { get; } = source;
}
