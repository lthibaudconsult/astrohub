using AstroHub.Astronomy;
using AstroHub.Equipment;
using AstroHub.Equipment.Simulation;
using AstroHub.Sequencer.Conditions;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Execution;
using AstroHub.Sequencer.Items;
using AstroHub.Server;

namespace AstroHub.Tests;

public class AstronomyTests
{
    private static readonly Observer Grenoble = new(45.19, 5.72);

    [Fact]
    public void Precession_round_trip_is_sub_arcsecond()
    {
        var date = new DateTimeOffset(2026, 10, 21, 22, 0, 0, TimeSpan.Zero);
        var (ra, dec) = Astro.PrecessFromJ2000(83.8221, -5.3911, date);
        Assert.InRange(ra - 83.8221, 0.25, 0.45);           // ~26 years of precession in RA at Orion
        var (ra0, dec0) = Astro.PrecessToJ2000(ra, dec, date);
        Assert.Equal(83.8221, ra0, 4);
        Assert.Equal(-5.3911, dec0, 4);
    }

    [Fact]
    public void Polaris_altitude_is_close_to_latitude()
    {
        var t = new DateTimeOffset(2026, 10, 21, 22, 0, 0, TimeSpan.Zero);
        var (ra, dec) = Astro.PrecessFromJ2000(37.95, 89.264, t);
        var alt = Astro.ToHorizontal(ra, dec, Grenoble, t).AltitudeDeg;
        Assert.InRange(alt, 44.0, 46.5);
    }

    [Fact]
    public void Night_events_are_ordered_and_plausible_in_october()
    {
        var noon = new DateTimeOffset(2026, 10, 21, 12, 0, 0, TimeSpan.FromHours(2));
        var n = Astro.Night(Grenoble, noon);
        Assert.True(n.Sunset < n.AstroDusk && n.AstroDusk < n.AstroDawn && n.AstroDawn < n.Sunrise);
        Assert.InRange(n.Sunset!.Value.ToOffset(TimeSpan.FromHours(2)).Hour, 18, 19);   // ~18:40 CEST
        Assert.InRange(n.AstroDawn!.Value.ToOffset(TimeSpan.FromHours(2)).Hour, 5, 6);  // ~06:20 CEST
    }

    [Fact]
    public void Visibility_finds_transit_of_a_circumpolar_object()
    {
        var from = new DateTimeOffset(2026, 10, 21, 18, 0, 0, TimeSpan.Zero);
        var v = Astro.Visibility(14.18, 60.72, Grenoble, from, from.AddHours(12)); // gamma Cas
        Assert.True(v.AlwaysUp);
        Assert.InRange(v.MaxAltitudeDeg, 70, 76);
    }
}

public class PlannerTests
{
    [Fact]
    public async Task Plan_compiles_and_runs_with_filters_and_flats()
    {
        var plan = new Plan
        {
            Name = "Test", EndMode = "none", ParkAtEnd = true,
            Flats = new FlatSettings { Enabled = true, Count = 2, Exposure = 0.1 },
            Targets =
            {
                new PlanTarget { Name = "M42", RaDeg = 83.82, DecDeg = -5.39, Window = new TargetWindow { Mode = "always" },
                    Groups = { new ExposureGroup { Filter = "Ha", Exposure = 1, Count = 2 }, new ExposureGroup { Filter = "OIII", Exposure = 1, Count = 1 } } },
                new PlanTarget { Name = "M31", RaDeg = 10.68, DecDeg = 41.27, Window = new TargetWindow { Mode = "always" }, Order = "cycle",
                    Groups = { new ExposureGroup { Filter = "R", Exposure = 1, Count = 2 }, new ExposureGroup { Filter = "G", Exposure = 1, Count = 2 } } },
            },
        };
        plan.Targets[0].Groups.RemoveAt(0); plan.Targets[1].Groups.RemoveAt(0); // drop the default group added by the constructor
        var root = PlanCompiler.Compile(plan, new Observer(45, 5), DateTimeOffset.Now);

        var cam = new SimulatedCamera("cam") { TimeScale = 0.001 };
        var mount = new SimulatedMount("mount");
        var wheel = new SimulatedFilterWheel("wheel", "L", "R", "G", "B", "Ha", "OIII");
        var panel = new SimulatedFlatPanel("panel");
        foreach (var d in new IDevice[] { cam, mount, wheel, panel }) await d.ConnectAsync();
        var store = new MemoryImageStore();
        var services = new SimpleServiceProvider()
            .Add<IEquipmentRegistry>(new EquipmentRegistry().Set(DeviceRole.Main, cam).Set(DeviceRole.Mount, mount).Set(DeviceRole.FilterWheel, wheel).Set(DeviceRole.FlatPanel, panel))
            .Add<IObserverProvider>(new StaticObserver(new Observer(45, 5)))
            .Add<IImageStore>(store);

        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, Ctx.Create(services));

        Assert.Equal(SequenceOutcome.Completed, result.Outcome);
        Assert.Equal(2, mount.SlewHistory.Count);
        Assert.True(mount.IsParked);
        // M42: Ha x2, OIII x1 ; M31 cycled R,G,R,G ; flats: one set per distinct filter (4 filters x 2)
        var lights = store.Saved.Where(s => s.Meta.ImageType.StartsWith("LIGHT")).Select(s => s.Meta.ImageType).ToList();
        Assert.Equal(new[] { "LIGHT_Ha", "LIGHT_Ha", "LIGHT_OIII", "LIGHT_R", "LIGHT_G", "LIGHT_R", "LIGHT_G" }, lights);
        Assert.Equal(8, store.Saved.Count(s => s.Meta.ImageType.StartsWith("FLAT")));
        Assert.Equal(false, panel.LightOn);
        Assert.Contains(cam.Requests, r => r.FrameType == "FLAT");
    }

    [Fact]
    public async Task StopAtTime_guard_never_loops()
    {
        var root = new SequentialContainer();
        root.Add(new StopAtTimeCondition { Until = DateTime.Now.AddHours(3).ToString("HH:mm") });
        root.Add(new RecordingItem("a"));
        await new Sequencer.Execution.Sequencer().RunAsync(root, Ctx.Create());
        Assert.Single(RecordingItem.Log.Value!);
    }

    [Fact]
    public void Dawn_end_time_is_resolved_from_the_observer()
    {
        var plan = new Plan { EndMode = "dawn" };
        var end = PlanCompiler.EndTime(plan, new Observer(45.19, 5.72), new DateTimeOffset(2026, 10, 21, 22, 0, 0, TimeSpan.FromHours(2)));
        Assert.Matches(@"^0[4-7]:\d\d$", end);
    }
}
