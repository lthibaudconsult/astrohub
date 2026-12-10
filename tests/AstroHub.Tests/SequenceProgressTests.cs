// Licensed under the Mozilla Public License 2.0.
using AstroHub.Equipment;
using AstroHub.Equipment.Simulation;
using AstroHub.Sequencer.Conditions;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;
using AstroHub.Sequencer.Items;
using AstroHub.Server;

namespace AstroHub.Tests;

public class SequenceProgressTests
{
    // Cible M42 → GoTo, boucle ×3 de [4 poses de 5 s, attente].
    private static SequentialContainer Plan(double waitSeconds = 2)
    {
        var root = new SequentialContainer { Name = "Nuit" };
        var target = new TargetContainer { Name = "M42 — Orion", TargetName = "M42", RaHours = 5.5881, DecDegrees = -5.3911 };
        target.Add(new SlewToTarget { Name = "GoTo M42" });
        var loop = new SequentialContainer { Name = "Boucle" };
        loop.Add(new LoopCondition { Iterations = 3 });
        loop.Add(new TakeExposure { Name = "Poses Ha", ExposureSeconds = 5, Count = 4 });
        loop.Add(new WaitForTimeSpan { Name = "Pause", Seconds = waitSeconds });
        target.Add(loop);
        root.Add(target);
        root.AttachTo(null);
        return root;
    }

    private static async Task<SimpleServiceProvider> Rig(IImageStore store)
    {
        var camera = new SimulatedCamera("main") { TimeScale = 0.0001 };
        var mount = new SimulatedMount("mount");
        await camera.ConnectAsync();
        await mount.ConnectAsync();
        return new SimpleServiceProvider()
            .Add<IEquipmentRegistry>(new EquipmentRegistry().SetCamera(DeviceRole.Main, camera).SetMount(mount))
            .Add<IImageStore>(store);
    }

    /// <summary>Calls a hook on each save, before the frame is counted as completed.</summary>
    private sealed class HookStore(Func<int, Task> onSave) : IImageStore
    {
        private int _n;
        public async Task<string> SaveAsync(ImageFrame frame, ImageMetadata metadata, CancellationToken token = default)
        {
            await onSave(++_n);
            return "memory://" + _n;
        }
    }

    [Fact]
    public void Fresh_sequence_counts_all_frames()
    {
        var root = Plan();
        var p = SequenceProgress.Compute(root, running: false, DateTimeOffset.UtcNow);
        Assert.Equal(12, p.FramesTotal);
        Assert.Equal(0, p.FramesDone);
        Assert.Equal(root.GetEstimatedDuration().TotalSeconds, p.RemainingSeconds, 3);
        Assert.Null(p.EstimatedEnd);
    }

    [Fact]
    public async Task Mid_run_reports_target_current_frame_and_next_step()
    {
        var root = Plan();
        var now = new DateTimeOffset(2026, 11, 19, 22, 0, 0, TimeSpan.Zero);
        SequenceProgressInfo? seen = null;
        using var cts = new CancellationTokenSource();
        var store = new HookStore(n =>
        {
            if (n == 2) { seen = SequenceProgress.Compute(root, running: true, now); cts.Cancel(); }
            return Task.CompletedTask;
        });
        await new Sequencer.Execution.Sequencer().RunAsync(root, Ctx.Create(await Rig(store)), cts.Token);

        Assert.NotNull(seen);
        Assert.Equal("M42 — Orion", seen!.Target);
        Assert.Equal("Items.TakeExposure", seen.CurrentTypeName);
        Assert.Equal("Poses Ha", seen.CurrentName);
        Assert.Equal(2, seen.FrameIndex);
        Assert.Equal(4, seen.FrameCount);
        Assert.Equal(1, seen.FramesDone);
        Assert.Equal(12, seen.FramesTotal);
        Assert.Equal("Pause", seen.NextName);
        Assert.Equal(3 * (4 * 5 + 2) - 5, seen.RemainingSeconds, 3);
        Assert.Equal(now.AddSeconds(seen.RemainingSeconds), seen.EstimatedEnd);
    }

    [Fact]
    public async Task Second_pass_counts_frames_of_completed_passes()
    {
        var root = Plan(waitSeconds: 0.01);
        SequenceProgressInfo? seen = null;
        using var cts = new CancellationTokenSource();
        var store = new HookStore(n =>
        {
            if (n == 6) { seen = SequenceProgress.Compute(root, running: true, DateTimeOffset.UtcNow); cts.Cancel(); }
            return Task.CompletedTask;
        });
        await new Sequencer.Execution.Sequencer().RunAsync(root, Ctx.Create(await Rig(store)), cts.Token);

        Assert.Equal(5, seen!.FramesDone);
        Assert.Equal(2, seen.FrameIndex);
        Assert.Equal(2 * (4 * 5 + 0.01) - 5, seen.RemainingSeconds, 3);
    }

    [Fact]
    public async Task Finished_sequence_has_nothing_remaining()
    {
        var root = Plan(waitSeconds: 0.01);
        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, Ctx.Create(await Rig(new MemoryImageStore())));
        Assert.Equal(SequenceOutcome.Completed, result.Outcome);

        var p = SequenceProgress.Compute(root, running: false, DateTimeOffset.UtcNow);
        Assert.Equal(0, p.RemainingSeconds);
        Assert.Equal(p.FramesTotal, p.FramesDone);
        Assert.Null(p.CurrentName);
        Assert.Null(p.EstimatedEnd);
    }

    [Fact]
    public async Task Failed_exposures_are_not_counted_as_done()
    {
        var root = Plan(waitSeconds: 0.01);
        var store = new HookStore(n => n % 4 == 0 ? throw new IOException("disque plein") : Task.CompletedTask);
        await new Sequencer.Execution.Sequencer().RunAsync(root, Ctx.Create(await Rig(store)));

        var p = SequenceProgress.Compute(root, running: false, DateTimeOffset.UtcNow);
        Assert.Equal(12, p.FramesTotal);
        Assert.Equal(9, p.FramesDone); // 3 poses enregistrées par passage, la 4ᵉ échoue
        Assert.Equal(0, p.RemainingSeconds);
    }

    [Fact]
    public void Empty_sequence_does_not_throw()
    {
        var p = SequenceProgress.Compute(new SequentialContainer(), running: true, DateTimeOffset.UtcNow);
        Assert.Equal(0, p.FramesTotal);
        Assert.Equal(0, p.RemainingSeconds);
        Assert.Null(p.Target);
        Assert.Null(p.NextName);
    }
}
