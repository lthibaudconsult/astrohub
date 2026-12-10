// Licensed under the Mozilla Public License 2.0.
using AstroHub.Equipment;
using AstroHub.Equipment.Simulation;
using AstroHub.Sequencer.Execution;
using AstroHub.Sequencer.Items;
using Xunit;

namespace AstroHub.Tests;

public class PlateSolveTests
{
    private static (EquipmentRegistry eq, SimulatedMount mount) Rig()
    {
        var mount = new SimulatedMount("Monture simulée");
        mount.ConnectAsync().Wait();
        var cam = new SimulatedCamera("Cam") { TimeScale = 0.001 };
        cam.ConnectAsync().Wait();
        var eq = new EquipmentRegistry().Set(DeviceRole.Main, cam).Set(DeviceRole.Mount, mount);
        return (eq, mount);
    }

    [Fact]
    public async Task Simulated_solver_returns_the_mounts_true_pointing()
    {
        var (eq, mount) = Rig();
        await mount.SlewAsync(new EquatorialCoordinates(5.5, -5.0));
        var solver = new SimulatedPlateSolver(() => mount.TrueSky, jitterArcmin: 0);
        var cam = eq.GetCamera(DeviceRole.Main)!;
        var frame = await cam.ExposeAsync(new ExposureRequest(0.1));
        var r = await solver.SolveAsync(frame.Data, frame.Format, null);
        Assert.True(r.Success);
        // True sky is the believed position plus the mount's mechanical offset, so it differs from the commanded slew.
        var sep = SkyMath.SeparationArcmin(r.RaHours, r.DecDegrees, 5.5, -5.0);
        Assert.True(sep > 5, $"expected a real pointing error, got {sep:0.0}'");
    }

    [Fact]
    public async Task CenterTarget_converges_through_solve_sync_reslew()
    {
        var (eq, mount) = Rig();
        var solver = new SimulatedPlateSolver(() => mount.TrueSky, jitterArcmin: 0.2);
        var services = new SimpleServiceProvider()
            .Add<IEquipmentRegistry>(eq)
            .Add<IPlateSolver>(solver);
        var target = new EquatorialCoordinates(5.5881, -5.3911);

        var item = new CenterTarget
        {
            InheritFromTarget = false, RaHours = target.RaHours, DecDegrees = target.DecDegrees,
            Seconds = 0.1, ToleranceArcmin = 2, MaxIterations = 8,
        };
        await item.RunAsync(Ctx.Create(services), default);

        // After centering, the mount's TRUE pointing is on target (not just what it believes).
        var sep = SkyMath.SeparationArcmin(mount.TrueSky.RaHours, mount.TrueSky.DecDegrees, target.RaHours, target.DecDegrees);
        Assert.True(sep <= 3, $"off by {sep:0.0}' after centering");
        Assert.True(mount.SlewHistory.Count >= 2, "auto-goto should re-slew at least once");
    }

    [Fact]
    public async Task CenterTarget_fails_cleanly_when_the_solver_never_succeeds()
    {
        var (eq, _) = Rig();
        var solver = new SimulatedPlateSolver(() => null); // no truth -> every solve fails
        var services = new SimpleServiceProvider().Add<IEquipmentRegistry>(eq).Add<IPlateSolver>(solver);
        var item = new CenterTarget { InheritFromTarget = false, RaHours = 1, DecDegrees = 1, Seconds = 0.1, MaxIterations = 2 };
        await item.RunAsync(Ctx.Create(services), default);
        Assert.Equal(AstroHub.Sequencer.Entities.SequenceEntityStatus.Failed, item.Status);
    }
}
