using System.Diagnostics;
using AstroHub.Sequencer.Conditions;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;

namespace AstroHub.Tests;

public class SequencerTests
{
    private static List<string> Log => RecordingItem.Log.Value!;

    [Fact]
    public async Task Sequential_container_runs_items_once_in_order()
    {
        var ctx = Ctx.Create();
        var root = new SequentialContainer();
        root.Add(new RecordingItem("a")); root.Add(new RecordingItem("b")); root.Add(new RecordingItem("c"));

        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Equal(SequenceOutcome.Completed, result.Outcome);
        Assert.Equal(new[] { "a", "b", "c" }, Log);
        Assert.All(root.Items, i => Assert.Equal(SequenceEntityStatus.Finished, i.Status));
    }

    [Fact]
    public async Task Loop_condition_repeats_the_container()
    {
        var ctx = Ctx.Create();
        var root = new SequentialContainer();
        root.Add(new LoopCondition { Iterations = 3 });
        root.Add(new RecordingItem("x")); root.Add(new RecordingItem("y"));

        await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Equal(new[] { "x", "y", "x", "y", "x", "y" }, Log);
    }

    [Fact]
    public async Task Attempts_retry_until_success()
    {
        var ctx = Ctx.Create();
        var root = new SequentialContainer();
        var flaky = new RecordingItem("flaky") { FailuresBeforeSuccess = 2, Attempts = 3 };
        root.Add(flaky);

        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Equal(SequenceOutcome.Completed, result.Outcome);
        Assert.Equal(3, Log.Count);
        Assert.Equal(SequenceEntityStatus.Finished, flaky.Status);
    }

    [Fact]
    public async Task ContinueOnError_moves_on_to_the_next_item()
    {
        var ctx = Ctx.Create();
        var root = new SequentialContainer();
        root.Add(new RecordingItem("bad") { AlwaysFail = true });
        root.Add(new RecordingItem("next"));

        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Equal(SequenceOutcome.Completed, result.Outcome);
        Assert.Equal(new[] { "bad", "next" }, Log);
        Assert.Equal(SequenceEntityStatus.Failed, root.Items[0].Status);
    }

    [Fact]
    public async Task AbortOnError_stops_the_whole_sequence()
    {
        var ctx = Ctx.Create();
        var root = new SequentialContainer();
        var inner = new SequentialContainer();
        inner.Add(new RecordingItem("bad") { AlwaysFail = true, ErrorBehavior = ErrorBehavior.AbortOnError });
        inner.Add(new RecordingItem("never1"));
        root.Add(inner);
        root.Add(new RecordingItem("never2"));

        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Equal(SequenceOutcome.Aborted, result.Outcome);
        Assert.Equal(new[] { "bad" }, Log);
    }

    [Fact]
    public async Task SkipContainerOnError_skips_siblings_but_parent_continues()
    {
        var ctx = Ctx.Create();
        var root = new SequentialContainer();
        var target = new SequentialContainer { Name = "target A" };
        target.Add(new RecordingItem("slew") { AlwaysFail = true, ErrorBehavior = ErrorBehavior.SkipContainerOnError });
        target.Add(new RecordingItem("expose A"));
        root.Add(target);
        root.Add(new RecordingItem("target B"));

        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Equal(SequenceOutcome.Completed, result.Outcome);
        Assert.Equal(new[] { "slew", "target B" }, Log);
        Assert.Equal(SequenceEntityStatus.Skipped, target.Items[1].Status);
    }

    [Fact]
    public async Task Ancestor_condition_stops_an_inner_loop()
    {
        var ctx = Ctx.Create();
        var root = new SequentialContainer();
        root.Add(new CountdownCondition { Remaining = 4 }); // only 4 items may start
        var loop = new SequentialContainer();
        loop.Add(new LoopCondition { Iterations = 100 });
        loop.Add(new RecordingItem("frame"));
        root.Add(loop);

        await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        // 1 check for the inner container itself, then 3 frames
        Assert.Equal(3, Log.Count);
    }

    [Fact]
    public async Task Triggers_run_between_items()
    {
        var ctx = Ctx.Create();
        var root = new SequentialContainer();
        root.Add(new EveryNTrigger { N = 2 });
        for (var i = 1; i <= 5; i++) root.Add(new RecordingItem($"f{i}"));

        await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Equal(new[] { "f1", "f2", "TRIGGER", "f3", "f4", "TRIGGER", "f5" }, Log);
    }

    [Fact]
    public async Task Parallel_container_runs_items_concurrently()
    {
        var ctx = Ctx.Create();
        var root = new ParallelContainer();
        root.Add(new RecordingItem("guide") { DelayMs = 300 });
        root.Add(new RecordingItem("slit") { DelayMs = 300 });
        root.Add(new RecordingItem("main") { DelayMs = 300 });

        var sw = Stopwatch.StartNew();
        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Equal(SequenceOutcome.Completed, result.Outcome);
        Assert.Equal(3, Log.Count);
        Assert.True(sw.ElapsedMilliseconds < 800, $"took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task Parallel_abort_cancels_siblings()
    {
        var ctx = Ctx.Create();
        var root = new ParallelContainer();
        root.Add(new RecordingItem("long") { DelayMs = 5000 });
        root.Add(new RecordingItem("bad") { DelayMs = 50, AlwaysFail = true, ErrorBehavior = ErrorBehavior.AbortOnError });

        var sw = Stopwatch.StartNew();
        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Equal(SequenceOutcome.Aborted, result.Outcome);
        Assert.True(sw.ElapsedMilliseconds < 2000);
        Assert.DoesNotContain("long", Log);
    }

    [Fact]
    public async Task Cancellation_is_reported()
    {
        var ctx = Ctx.Create();
        var root = new SequentialContainer();
        root.Add(new RecordingItem("slow") { DelayMs = 5000 });
        using var cts = new CancellationTokenSource(100);

        var result = await new Sequencer.Execution.Sequencer().RunAsync(root, ctx, cts.Token);

        Assert.Equal(SequenceOutcome.Cancelled, result.Outcome);
    }

    [Fact]
    public async Task Events_are_published_for_every_state_change()
    {
        var hub = new SequenceEventHub();
        var ctx = Ctx.Create(hub: hub);
        var root = new SequentialContainer { Name = "root" };
        root.Add(new RecordingItem("a"));

        await new Sequencer.Execution.Sequencer().RunAsync(root, ctx);

        Assert.Contains(hub.History, e => e.EntityName == "a" && e.Status == SequenceEntityStatus.Running);
        Assert.Contains(hub.History, e => e.EntityName == "a" && e.Status == SequenceEntityStatus.Finished);
        Assert.Equal(SequenceEntityStatus.Finished, hub.History[^1].Status);
        Assert.Equal("root", hub.History[^1].EntityName);
    }
}
