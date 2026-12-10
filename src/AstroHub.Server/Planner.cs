// Licensed under the Mozilla Public License 2.0.
using AstroHub.Astronomy;
using AstroHub.Equipment;
using AstroHub.Sequencer.Conditions;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Items;

namespace AstroHub.Server;

// ASIAIR-style plan: a night, a list of targets, and per target a list of exposure groups.
// It compiles to the advanced sequencer (blocks), which stays available for power users.

public sealed class ExposureGroup
{
    public string Filter { get; set; } = "";
    public double Exposure { get; set; } = 60;
    public int Count { get; set; } = 10;
    public int? Gain { get; set; }
    public int Binning { get; set; } = 1;
    public string Type { get; set; } = "LIGHT";
}

public sealed class TargetWindow
{
    /// <summary>"always" (whole plan), "time" (start/end local time), "altitude" (while above MinAltitude).</summary>
    public string Mode { get; set; } = "altitude";
    public string Start { get; set; } = "21:00";
    public string End { get; set; } = "02:00";
    public double MinAltitude { get; set; } = 30;
}

public sealed class PlanTarget
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "";
    public string? Catalog { get; set; }
    public double RaDeg { get; set; }
    public double DecDeg { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Slew { get; set; } = true;
    public TargetWindow Window { get; set; } = new();
    /// <summary>"sequential" = each group to completion; "cycle" = one frame of each group in turn (LRGB rotation).</summary>
    public string Order { get; set; } = "sequential";
    public List<ExposureGroup> Groups { get; set; } = new() { new ExposureGroup() };
}

public sealed class FlatSettings
{
    public bool Enabled { get; set; }
    public int Brightness { get; set; } = 128;
    public double Exposure { get; set; } = 1;
    public int Count { get; set; } = 20;
}

public sealed class Plan
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public string Name { get; set; } = "Nouveau plan";
    /// <summary>"now" or "time".</summary>
    public string StartMode { get; set; } = "now";
    public string StartTime { get; set; } = "21:30";
    /// <summary>"dawn" (astronomical dawn), "time", or "none".</summary>
    public string EndMode { get; set; } = "dawn";
    public string EndTime { get; set; } = "05:00";
    public bool Cool { get; set; }
    public double CoolTemperature { get; set; } = -10;
    public bool WarmAtEnd { get; set; } = true;
    public bool ParkAtEnd { get; set; } = true;
    public FlatSettings Flats { get; set; } = new();
    public List<PlanTarget> Targets { get; set; } = new();
}

public sealed class PlanBook
{
    public string? ActiveId { get; set; }
    public List<Plan> Plans { get; set; } = new();
}

public static class PlanCompiler
{
    public static SequentialContainer Compile(Plan plan, Observer observer, DateTimeOffset now)
    {
        var root = new SequentialContainer { Name = plan.Name };

        if (plan.StartMode == "time")
            root.Add(new WaitUntilTime { Name = $"Début à {plan.StartTime}", Time = plan.StartTime });
        if (plan.Cool)
            root.Add(new CoolCamera { Name = $"Refroidir à {plan.CoolTemperature:0} °C", TargetCelsius = plan.CoolTemperature, ErrorBehavior = ErrorBehavior.ContinueOnError });

        var targets = new SequentialContainer { Name = "Cibles" };
        var end = EndTime(plan, observer, now);
        if (end != null) targets.Add(new StopAtTimeCondition { Name = $"Fin du plan à {end}", Until = end });
        root.Add(targets);

        foreach (var t in plan.Targets.Where(t => t.Enabled))
        {
            var tc = new TargetContainer { Name = t.Name, TargetName = t.Name, RaHours = t.RaDeg / 15, DecDegrees = t.DecDeg };
            switch (t.Window.Mode)
            {
                case "time":
                    tc.Add(new WaitUntilTime { Name = $"Attendre {t.Window.Start}", Time = t.Window.Start });
                    tc.Add(new StopAtTimeCondition { Name = $"Jusqu'à {t.Window.End}", Until = t.Window.End });
                    break;
                case "altitude":
                    tc.Add(new WaitForAltitude { Name = $"Attendre {t.Window.MinAltitude:0}° d'altitude", MinAltitude = t.Window.MinAltitude });
                    tc.Add(new AltitudeAboveCondition { Name = $"Au-dessus de {t.Window.MinAltitude:0}°", MinAltitude = t.Window.MinAltitude });
                    break;
            }
            if (t.Slew) tc.Add(new SlewToTarget { Name = $"GoTo {t.Name}", Attempts = 2, ErrorBehavior = ErrorBehavior.SkipContainerOnError });

            var groups = t.Groups.Where(g => g.Count > 0).ToList();
            if (t.Order == "cycle" && groups.Count > 1)
            {
                var cycle = new SequentialContainer { Name = "Rotation des filtres" };
                cycle.Add(new LoopCondition { Name = "Cycles", Iterations = groups.Max(g => g.Count) });
                foreach (var g in groups) cycle.Add(Exposure(g, 1));
                tc.Add(cycle);
            }
            else foreach (var g in groups) tc.Add(Exposure(g, g.Count));
            targets.Add(tc);
        }

        if (plan.Flats.Enabled)
        {
            var flats = new SequentialContainer { Name = "Flats" };
            flats.Add(new FlatPanelControl { Name = "Panneau allumé", LightOn = true, Brightness = plan.Flats.Brightness, CoverOpen = false, ErrorBehavior = ErrorBehavior.SkipContainerOnError });
            foreach (var f in plan.Targets.Where(t => t.Enabled).SelectMany(t => t.Groups).Select(g => g.Filter).Distinct())
                flats.Add(new TakeExposure { Name = $"Flats {f}".Trim(), Filter = string.IsNullOrWhiteSpace(f) ? null : f, ExposureSeconds = plan.Flats.Exposure, Count = plan.Flats.Count, ImageType = "FLAT" });
            flats.Add(new FlatPanelControl { Name = "Panneau éteint", LightOn = false, Brightness = null, CoverOpen = null });
            root.Add(flats);
        }
        if (plan.ParkAtEnd) root.Add(new ParkMount { Name = "Parquer la monture", ErrorBehavior = ErrorBehavior.ContinueOnError });
        if (plan.Cool && plan.WarmAtEnd) root.Add(new WarmCamera { Name = "Arrêter le refroidissement", ErrorBehavior = ErrorBehavior.ContinueOnError });
        return root;
    }

    private static TakeExposure Exposure(ExposureGroup g, int count) => new()
    {
        Name = $"{(string.IsNullOrWhiteSpace(g.Filter) ? "" : g.Filter + " · ")}{count} × {g.Exposure:0.##} s",
        Filter = string.IsNullOrWhiteSpace(g.Filter) ? null : g.Filter,
        ExposureSeconds = g.Exposure, Count = count, Gain = g.Gain, Binning = Math.Max(1, g.Binning), ImageType = g.Type,
    };

    public static string? EndTime(Plan plan, Observer observer, DateTimeOffset now)
    {
        switch (plan.EndMode)
        {
            case "time": return plan.EndTime;
            case "dawn":
                var local = now.ToLocalTime();
                var noon = new DateTimeOffset(local.Date.AddHours(local.Hour < 12 ? -12 : 12), local.Offset);
                var night = Astro.Night(observer, noon);
                return night.AstroDawn?.ToLocalTime().ToString("HH:mm");
            default: return null;
        }
    }
}
