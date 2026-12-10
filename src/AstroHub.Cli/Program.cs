// Licensed under the Mozilla Public License 2.0.
using System.Text.Json;
using AstroHub.Equipment;
using AstroHub.Equipment.Indi;
using AstroHub.Equipment.Simulation;
using AstroHub.Sequencer.Conditions;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;
using AstroHub.Sequencer.Items;
using AstroHub.Sequencer.Serialization;

var registry = SequenceEntityRegistry.CreateDefault().RegisterAssembly(typeof(TakeExposure).Assembly);
var serializer = new SequenceSerializer(registry);
var opts = Options.Parse(args.Skip(1));

switch (args.FirstOrDefault())
{
    case "catalog":
        Console.WriteLine(JsonSerializer.Serialize(registry.Catalog(), SequenceSerializer.Options));
        return 0;

    case "sample":
        var path = args.ElementAtOrDefault(1) ?? "sample.sequence.json";
        File.WriteAllText(path, serializer.Serialize(Samples.M42()));
        Console.WriteLine($"Sample written to {path}");
        return 0;

    case "devices":
        await using (var client = new IndiClient())
        {
            var (host, port) = opts.Indi;
            await client.ConnectAsync(host, port);
            await Task.Delay(1500);
            foreach (var group in client.Properties.GroupBy(p => p.Device).OrderBy(g => g.Key))
                Console.WriteLine($"{group.Key}  ({group.Count()} properties, connected: {group.Any(p => p.Name == "CONNECTION" && p.IsOn("CONNECT"))})");
        }
        return 0;

    case "run":
        return await Run(args.ElementAtOrDefault(1) ?? throw new ArgumentException("usage: astrohub run <sequence.json> [options]"), opts);

    default:
        Console.WriteLine("""
            AstroHub sequencer prototype

              astrohub catalog                     list sequence entities and their parameters (JSON)
              astrohub sample [file]               write a sample sequence (M42)
              astrohub devices [--indi host:port]  list INDI devices
              astrohub run <file> [options]        run a sequence

            run options:
              --sim                     use built-in simulated devices (no INDI needed)
              --indi host:port          INDI server (default localhost:7624)
              --camera NAME             INDI device for role Main   (default "CCD Simulator")
              --guide-camera NAME       INDI device for role Guide  (optional)
              --mount NAME              INDI telescope              (default "Telescope Simulator")
              --out DIR                 image folder                (default ./captures)
            """);
        return args.Length == 0 ? 0 : 1;
}

async Task<int> Run(string file, Options o)
{
    var root = serializer.Deserialize(File.ReadAllText(file));
    var equipment = new EquipmentRegistry();
    IndiClient? indi = null;

    if (o.Simulated)
    {
        equipment.SetCamera(DeviceRole.Main, new SimulatedCamera("Sim Main") { TimeScale = 0.05 })
                 .SetCamera(DeviceRole.Guide, new SimulatedCamera("Sim Guide") { TimeScale = 0.05 })
                 .SetMount(new SimulatedMount("Sim Mount"));
    }
    else
    {
        indi = new IndiClient();
        indi.MessageReceived += m => Console.WriteLine($"  [indi] {m.Device}: {m.Text}");
        var (host, port) = o.Indi;
        Console.WriteLine($"Connecting to INDI {host}:{port}...");
        await indi.ConnectAsync(host, port);
        equipment.SetCamera(DeviceRole.Main, new IndiCamera(indi, o.Camera)).SetMount(new IndiMount(indi, o.Mount));
        if (o.GuideCamera != null) equipment.SetCamera(DeviceRole.Guide, new IndiCamera(indi, o.GuideCamera));
    }

    foreach (var d in equipment.All)
    {
        Console.WriteLine($"Connecting {d.Name}...");
        await d.ConnectAsync();
    }

    var hub = new SequenceEventHub();
    hub.Published += e => Console.WriteLine($"{e.Time:HH:mm:ss} {e.Status,-9} {e.EntityName}{(e.Message is null ? "" : " - " + e.Message)}");
    var services = new SimpleServiceProvider()
        .Add<IEquipmentRegistry>(equipment)
        .Add<IImageStore>(new FileImageStore(o.Out));

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

    Console.WriteLine($"Estimated duration: {root.GetEstimatedDuration():hh\\:mm\\:ss}");
    var result = await new Sequencer().RunAsync(root, new SequenceContext(services, hub), cts.Token);
    Console.WriteLine($"Result: {result.Outcome}");
    foreach (var p in result.Problems) Console.WriteLine($"  - {p}");
    if (result.Error != null) Console.WriteLine($"  {result.Error.Message}");

    if (indi != null) await indi.DisposeAsync();
    return result.Outcome == SequenceOutcome.Completed ? 0 : 2;
}

sealed record Options(bool Simulated, (string Host, int Port) Indi, string Camera, string? GuideCamera, string Mount, string Out)
{
    public static Options Parse(IEnumerable<string> args)
    {
        var a = args.ToList();
        string? Get(string key) { var i = a.IndexOf(key); return i >= 0 && i + 1 < a.Count ? a[i + 1] : null; }
        var indi = (Get("--indi") ?? "localhost:7624").Split(':');
        return new Options(a.Contains("--sim"), (indi[0], indi.Length > 1 ? int.Parse(indi[1]) : 7624),
            Get("--camera") ?? "CCD Simulator", Get("--guide-camera"), Get("--mount") ?? "Telescope Simulator", Get("--out") ?? "captures");
    }
}

static class Samples
{
    /// <summary>Slew to M42, 3 x 2 s lights, wait, repeat twice.</summary>
    public static SequentialContainer M42()
    {
        var root = new SequentialContainer { Name = "Night plan" };
        var target = new TargetContainer { Name = "M42", TargetName = "M42", RaHours = 5.5881, DecDegrees = -5.3911 };
        target.Add(new SlewToTarget { Name = "Slew to M42", Attempts = 2, ErrorBehavior = ErrorBehavior.SkipContainerOnError });
        var loop = new SequentialContainer { Name = "Imaging loop" };
        loop.Add(new LoopCondition { Iterations = 2 });
        loop.Add(new TakeExposure { Name = "Lights 2 s", ExposureSeconds = 2, Count = 3 });
        loop.Add(new WaitForTimeSpan { Name = "Settle", Seconds = 1 });
        target.Add(loop);
        root.Add(target);
        return root;
    }
}
