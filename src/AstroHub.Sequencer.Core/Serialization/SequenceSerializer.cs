// Licensed under the Mozilla Public License 2.0.
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;

namespace AstroHub.Sequencer.Serialization;

/// <summary>
/// Maps stable type names ("Core.Loop", "Items.TakeExposure"...) to CLR types. Plugins register
/// their own assemblies. The same registry feeds the client catalog (generic parameter editor).
/// </summary>
public sealed class SequenceEntityRegistry
{
    private readonly Dictionary<string, Type> _byName = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, SequenceEntityAttribute> _byType = new();

    public SequenceEntityRegistry RegisterAssembly(Assembly assembly)
    {
        foreach (var t in assembly.GetTypes())
        {
            if (t.IsAbstract || !typeof(ISequenceEntity).IsAssignableFrom(t)) continue;
            var attr = t.GetCustomAttribute<SequenceEntityAttribute>();
            if (attr == null) continue;
            _byName[attr.TypeName] = t;
            _byType[t] = attr;
        }
        return this;
    }

    public static SequenceEntityRegistry CreateDefault() => new SequenceEntityRegistry().RegisterAssembly(typeof(SequenceEntityRegistry).Assembly);

    public Type Resolve(string typeName) =>
        _byName.TryGetValue(typeName, out var t) ? t : throw new JsonException($"Unknown sequence entity type '{typeName}'.");

    public string NameOf(Type type) =>
        _byType.TryGetValue(type, out var a) ? a.TypeName : throw new JsonException($"Type {type.Name} is not registered (missing [SequenceEntity]?).");

    /// <summary>Description of every registered entity and its editable parameters, sent to clients.</summary>
    public IReadOnlyList<EntityDescriptor> Catalog() =>
        _byType.Select(kv => new EntityDescriptor(
                kv.Value.TypeName, kv.Value.DisplayName, kv.Value.Category, kv.Value.Description,
                Kind(kv.Key),
                ParameterProperties(kv.Key).Select(p =>
                {
                    var pa = p.GetCustomAttribute<ParameterAttribute>();
                    return new ParameterDescriptor(JsonNamingPolicy.CamelCase.ConvertName(p.Name), TypeLabel(p.PropertyType),
                        pa?.Unit, double.IsNaN(pa?.Min ?? double.NaN) ? null : pa!.Min,
                        double.IsNaN(pa?.Max ?? double.NaN) ? null : pa!.Max,
                        pa?.Description,
                        p.PropertyType.IsEnum ? Enum.GetNames(p.PropertyType) : null);
                }).ToList()))
            .OrderBy(d => d.Category).ThenBy(d => d.TypeName).ToList();

    internal static IEnumerable<PropertyInfo> ParameterProperties(Type t) =>
        t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
         .Where(p => p.CanRead && p.CanWrite && p.GetSetMethod() != null && p.GetCustomAttribute<JsonIgnoreAttribute>() == null);

    private static string Kind(Type t) =>
        typeof(ISequenceContainer).IsAssignableFrom(t) ? "container" :
        typeof(ISequenceCondition).IsAssignableFrom(t) ? "condition" :
        typeof(ISequenceTrigger).IsAssignableFrom(t) ? "trigger" : "item";

    private static string TypeLabel(Type t) =>
        t == typeof(string) ? "string" : t == typeof(bool) ? "boolean" : t.IsEnum ? "enum" :
        t == typeof(int) || t == typeof(long) ? "integer" : t == typeof(double) || t == typeof(float) ? "number" : t.Name;
}

public sealed record ParameterDescriptor(string Name, string Type, string? Unit, double? Min, double? Max, string? Description, string[]? Values);
public sealed record EntityDescriptor(string TypeName, string DisplayName, string? Category, string? Description, string Kind, IReadOnlyList<ParameterDescriptor> Parameters);

/// <summary>
/// Sequence files: plain JSON, one object per entity with a "type" discriminator and its
/// parameters; containers carry "items", "conditions" and "triggers" arrays.
/// </summary>
public sealed class SequenceSerializer(SequenceEntityRegistry registry)
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public string Serialize(SequenceContainer root) => ToNode(root).ToJsonString(Options);

    public SequenceContainer Deserialize(string json)
    {
        var node = JsonNode.Parse(json) as JsonObject ?? throw new JsonException("A sequence must be a JSON object.");
        return FromNode(node) as SequenceContainer ?? throw new JsonException("The root of a sequence must be a container.");
    }

    private JsonObject ToNode(ISequenceEntity entity)
    {
        var obj = new JsonObject { ["type"] = registry.NameOf(entity.GetType()) };
        foreach (var p in SequenceEntityRegistry.ParameterProperties(entity.GetType()))
            obj[JsonNamingPolicy.CamelCase.ConvertName(p.Name)] = JsonSerializer.SerializeToNode(p.GetValue(entity), p.PropertyType, Options);

        if (entity is ISequenceContainer c)
        {
            obj["conditions"] = new JsonArray(c.Conditions.Select(x => (JsonNode)ToNode(x)).ToArray());
            obj["triggers"] = new JsonArray(c.Triggers.Select(x => (JsonNode)ToNode(x)).ToArray());
            obj["items"] = new JsonArray(c.Items.Select(x => (JsonNode)ToNode(x)).ToArray());
        }
        return obj;
    }

    private ISequenceEntity FromNode(JsonObject obj)
    {
        var typeName = obj["type"]?.GetValue<string>() ?? throw new JsonException("Missing \"type\".");
        var type = registry.Resolve(typeName);
        var entity = (ISequenceEntity)(Activator.CreateInstance(type) ?? throw new JsonException($"Cannot create {typeName}."));

        foreach (var p in SequenceEntityRegistry.ParameterProperties(type))
        {
            var key = JsonNamingPolicy.CamelCase.ConvertName(p.Name);
            if (obj.TryGetPropertyValue(key, out var value) && value != null)
                p.SetValue(entity, value.Deserialize(p.PropertyType, Options));
        }

        if (entity is ISequenceContainer c)
        {
            foreach (var n in Children(obj, "conditions")) c.Add((ISequenceCondition)FromNode(n));
            foreach (var n in Children(obj, "triggers")) c.Add((ISequenceTrigger)FromNode(n));
            foreach (var n in Children(obj, "items")) c.Add((ISequenceItem)FromNode(n));
        }
        return entity;
    }

    private static IEnumerable<JsonObject> Children(JsonObject obj, string key) =>
        (obj[key] as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
}
