// Licensed under the Mozilla Public License 2.0.
namespace AstroHub.Server;

public sealed class HubOptions
{
    public string Urls { get; set; } = "http://0.0.0.0:8624";
    public bool Simulated { get; set; }
    public string IndiHost { get; set; } = "localhost";
    public int IndiPort { get; set; } = 7624;
    public string MainCamera { get; set; } = "CCD Simulator";
    public string? GuideCamera { get; set; }
    public string Mount { get; set; } = "Telescope Simulator";
    public string CapturesFolder { get; set; } = "captures";
    public string SequenceFile { get; set; } = "current.sequence.json";
    /// <summary>Profile, plans, current sequence and (relative) captures live here.</summary>
    public string DataFolder { get; set; } = "data";
}
