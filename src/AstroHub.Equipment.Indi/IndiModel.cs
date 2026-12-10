// Licensed under the Mozilla Public License 2.0.
using System.Globalization;

namespace AstroHub.Equipment.Indi;

public enum IndiPropertyKind { Text, Number, Switch, Light, Blob }
public enum IndiState { Idle, Ok, Busy, Alert }

/// <summary>One INDI property vector (e.g. CCD_EXPOSURE) with its elements.</summary>
public sealed class IndiProperty
{
    public IndiProperty(string device, string name, IndiPropertyKind kind)
    {
        Device = device; Name = name; Kind = kind;
    }

    public string Device { get; }
    public string Name { get; }
    public IndiPropertyKind Kind { get; }
    public string? Label { get; internal set; }
    public string? Group { get; internal set; }
    public string? Permission { get; internal set; }
    public string? Rule { get; internal set; }
    public IndiState State { get; internal set; }
    /// <summary>Raw element values as sent by the driver ("On"/"Off" for switches).</summary>
    public Dictionary<string, string> Elements { get; } = new(StringComparer.Ordinal);
    /// <summary>Last BLOB per element (decoded bytes + format such as ".fits").</summary>
    public Dictionary<string, (byte[] Data, string Format)> Blobs { get; } = new(StringComparer.Ordinal);

    public double GetNumber(string element) => IndiNumber.Parse(Elements[element]);
    public bool IsOn(string element) => Elements.TryGetValue(element, out var v) && v.Trim().Equals("On", StringComparison.OrdinalIgnoreCase);
    public override string ToString() => $"{Device}.{Name} [{Kind}, {State}]";
}

public static class IndiNumber
{
    /// <summary>Parses INDI numbers, including sexagesimal forms such as "5:35:17.3" or "-5 23 28".</summary>
    public static double Parse(string text)
    {
        text = text.Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
        var parts = text.Split(new[] { ':', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is < 2 or > 3) throw new FormatException($"Not an INDI number: '{text}'");
        var negative = parts[0].StartsWith('-');
        var value = Math.Abs(double.Parse(parts[0], CultureInfo.InvariantCulture));
        value += double.Parse(parts[1], CultureInfo.InvariantCulture) / 60.0;
        if (parts.Length == 3) value += double.Parse(parts[2], CultureInfo.InvariantCulture) / 3600.0;
        return negative ? -value : value;
    }

    public static string Format(double value) => value.ToString("0.##########", CultureInfo.InvariantCulture);
}

public sealed record IndiMessage(string? Device, DateTimeOffset Time, string Text);
