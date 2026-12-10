using AstroHub.Equipment;
using AstroHub.Equipment.Simulation;
using AstroHub.Sequencer.Conditions;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;
using AstroHub.Sequencer.Items;
using AstroHub.Sequencer.Serialization;

namespace AstroHub.Tests;

public class SerializationAndItemsTests
{
    private static SequenceEntityRegistry Registry() =>
        SequenceEntityRegistry.CreateDefault().RegisterAssembly(typeof(TakeExposure).Assembly).RegisterAssembly(typeof(RecordingItem).Assembly);

    private static SequentialContainer SamplePlan()
    {
        var root = new SequentialContainer { Name = "Night" };
        var target = new TargetContainer { Name = "M42", TargetName = "M42", RaHours = 5.5881, DecDegrees = -5.3911 };
        target.Add(new SlewToTarget { Name = "Slew", Attempts = 2, ErrorBehavior = ErrorBehavior.SkipContainerOnError });
        var loop = new SequentialContainer { Name = "Loop" };
        loop.Add(new LoopCondition { Iterations = 2 });
        loop.Add(new TakeExposure { Name = "Lights", ExposureSeconds = 1, Count = 3, Gain = 120 });
        loop.Add(new TakeExposure { Name = "Guide frame", Role = DeviceRole.Guide, ExposureSeconds = 0.5, Count = 1 });
        target.Add(loop);
        root.Add(target);
        return root;
    }

    [Fact]
    public void Round_trip_preserves_structure_and_parameters()
    {
        var serializer = new SequenceSerializer(Registry());
        var json = serializer.Serialize(SamplePlan());
        var back = serializer.Deserialize(json);

        Assert.Equal(json, serializer.Serialize(back));
        var target = Assert.IsType<TargetContainer>(back.Items.Single());
        Assert.Equal(-5.3911, target.DecDegrees);
        var loop = Assert.IsType<SequentialContainer>(target.Items[1]);
        Assert.Equal(2, Assert.IsType<LoopCondition>(loop.Conditions.Single()).Iterations);
        var lights = Assert.IsType<TakeExposure>(loop.Items[0]);
        Assert.Equal(120, lights.Gain);
        Assert.Same(loop, lights.Parent);
        Assert.Contains("\"type\": \"Items.TakeExposure\"", json);
        Assert.Contains("\"role\": \"Guide\"", json);
    }

    [Fact]
    public void Catalog_describes_parameters_for_the_client_editor()
    {
        var catalog = Registry().Catalog();
        var take = catalog.Single(d => d.TypeName == "Items.TakeExposure");
        Assert.Equal("item", take.Kind);
        var exposure = take.Parameters.Single(p => p.Name == "exposureSeconds");
        Assert.Equal("s", exposure.Unit);
        Assert.Equal("number", exposure.Type);
        Assert.Contains("SlitViewer", take.Parameters.Single(p => p.Name == "role").Values!);
        Assert.Equal("container", catalog.Single(d => d.TypeName == "Core.Target").Kind);
    }

    [Fact]
    public void Unknown_type_is_rejected_with_a_clear_message()
    {
        var serializer = new SequenceSerializer(Registry());
        var ex = Assert.ThrowsAny<Exception>(() => serializer.Deserialize("{\"type\":\"Plugin.Missing\"}"));
        Assert.Contains("Plugin.Missing", ex.Message);
    }

    [Fact]
    public async Task Full_plan_runs_against_simulated_equipment()
    {
        var main = new SimulatedCamera("main") { TimeScale = 0.001 };
        var guide = new SimulatedCamera("guide") { TimeScale = 0.001 };
        var mount = new SimulatedMount("mount");
        foreach (var d in new IDevice[] { main, guide, mount }) await d.ConnectAsync();
        var store = new MemoryImageStore();
        var services = new SimpleServiceProvider()
            .Add<IEquipmentRegistry>(new EquipmentRegistry().SetCamera(DeviceRole.Main, main).SetCamera(DeviceRole.Guide, guide).SetMount(mount))
            .Add<IImageStore>(store);

        var plan = SamplePlan();
        var result = await new Sequencer.Execution.Sequencer().RunAsync(plan, Ctx.Create(services));

        Assert.Equal(SequenceOutcome.Completed, result.Outcome);
        Assert.Equal(new EquatorialCoordinates(5.5881, -5.3911), mount.SlewHistory.Single());
        Assert.Equal(6, main.ExposureCount);
        Assert.Equal(2, guide.ExposureCount);
        Assert.Equal(8, store.Saved.Count);
        Assert.All(store.Saved, s => Assert.Equal("M42", s.Meta.Target));
        Assert.Equal(TimeSpan.FromSeconds(60 + 2 * (3 + 0.5)), plan.GetEstimatedDuration());
    }

    [Fact]
    public async Task Missing_role_is_reported_before_anything_moves()
    {
        var mount = new SimulatedMount("mount");
        await mount.ConnectAsync();
        var services = new SimpleServiceProvider()
            .Add<IEquipmentRegistry>(new EquipmentRegistry().SetMount(mount))
            .Add<IImageStore>(new MemoryImageStore());

        var result = await new Sequencer.Execution.Sequencer().RunAsync(SamplePlan(), Ctx.Create(services));

        Assert.Equal(SequenceOutcome.InvalidSequence, result.Outcome);
        Assert.Contains(result.Problems, p => p.Contains("role Main"));
        Assert.Contains(result.Problems, p => p.Contains("role Guide"));
        Assert.Empty(mount.SlewHistory);
    }

    [Fact]
    public async Task Failed_slew_skips_the_target_and_retries_first()
    {
        var main = new SimulatedCamera("main") { TimeScale = 0.001 };
        await main.ConnectAsync();
        var mount = new SimulatedMount("mount"); // not connected: every slew fails
        var services = new SimpleServiceProvider()
            .Add<IEquipmentRegistry>(new EquipmentRegistry().SetCamera(DeviceRole.Main, main).SetCamera(DeviceRole.Guide, main).SetMount(mount))
            .Add<IImageStore>(new MemoryImageStore());
        var hub = new SequenceEventHub();

        var result = await new Sequencer.Execution.Sequencer().RunAsync(SamplePlan(), Ctx.Create(services, hub));

        Assert.Equal(SequenceOutcome.Completed, result.Outcome);
        Assert.Equal(0, main.ExposureCount);
        Assert.Equal(2, hub.History.Count(e => e.EntityName == "Slew" && e.Message?.Contains("failed") == true));
    }
}
