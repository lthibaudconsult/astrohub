// Licensed under the Mozilla Public License 2.0.
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AstroHub.Equipment;
using AstroHub.Equipment.Indi;
using AstroHub.Sequencer.Execution;
using AstroHub.Sequencer.Items;
using Xunit;

namespace AstroHub.Tests;

public class SimulatedGuiderTests
{
    [Fact]
    public async Task Start_then_dither_through_the_sequence_items()
    {
        var guider = new SimulatedGuider { TimeScale = 1000 };
        await guider.ConnectAsync();
        var services = new SimpleServiceProvider().Add<IEquipmentRegistry>(new EquipmentRegistry().Set(DeviceRole.Guider, guider));
        var ctx = Ctx.Create(services);

        await new StartGuiding { SettleTimeSeconds = 1 }.RunAsync(ctx, default);
        Assert.Equal(GuiderState.Guiding, guider.State);
        Assert.NotNull(guider.Stats);

        await new Dither { Pixels = 3, SettleTimeSeconds = 1 }.RunAsync(ctx, default);
        Assert.Equal(1, guider.DitherCount);

        await new StopGuiding().RunAsync(ctx, default);
        Assert.Equal(GuiderState.Stopped, guider.State);
    }

    [Fact]
    public async Task Dither_without_guiding_is_rejected()
    {
        var guider = new SimulatedGuider { TimeScale = 1000 };
        await guider.ConnectAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            guider.DitherAsync(3, false, new SettleSettings(), default));
    }
}

/// <summary>A minimal PHD2 event server: answers JSON-RPC and emits a SettleDone after guide/dither.</summary>
internal sealed class FakePhd2Server : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    public List<string> Methods { get; } = new();
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public void Start()
    {
        _listener.Start();
        _loop = Task.Run(async () =>
        {
            using var client = await _listener.AcceptTcpClientAsync(_cts.Token);
            var stream = client.GetStream();
            // PHD2 greets the client with a Version event.
            await Write(stream, "{\"Event\":\"Version\",\"PHDVersion\":\"2.6.11\"}");
            var buf = new byte[8192];
            var sb = new StringBuilder();
            while (!_cts.IsCancellationRequested)
            {
                int n;
                try { n = await stream.ReadAsync(buf, _cts.Token); } catch { break; }
                if (n == 0) break;
                sb.Append(Encoding.UTF8.GetString(buf, 0, n));
                int nl;
                while ((nl = sb.ToString().IndexOf('\n')) >= 0)
                {
                    var line = sb.ToString(0, nl).Trim();
                    sb.Remove(0, nl + 1);
                    if (line.Length == 0) continue;
                    var doc = JsonDocument.Parse(line);
                    var method = doc.RootElement.GetProperty("method").GetString()!;
                    var id = doc.RootElement.GetProperty("id").GetInt32();
                    Methods.Add(method);
                    object result = method == "get_app_state" ? "Stopped" : 0;
                    await Write(stream, JsonSerializer.Serialize(new Dictionary<string, object> { ["jsonrpc"] = "2.0", ["result"] = result, ["id"] = id }));
                    if (method is "guide" or "dither")
                    {
                        await Write(stream, "{\"Event\":\"SettleBegin\"}");
                        await Write(stream, "{\"Event\":\"SettleDone\",\"status\":0}");
                    }
                }
            }
        });
    }

    private static async Task Write(Stream s, string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json + "\r\n");
        await s.WriteAsync(bytes);
        await s.FlushAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await _cts.CancelAsync();
        _listener.Stop();
        if (_loop != null) try { await _loop; } catch { }
    }
}

public class Phd2GuiderTests
{
    [Fact]
    public async Task Guides_and_dithers_against_a_fake_phd2_server()
    {
        await using var server = new FakePhd2Server();
        server.Start();
        await using var guider = new Phd2Guider("127.0.0.1", server.Port) { CommandTimeout = TimeSpan.FromSeconds(5) };
        await guider.ConnectAsync();

        await guider.StartGuidingAsync(new SettleSettings(1.5, 1, 5));
        Assert.Equal(GuiderState.Guiding, guider.State);

        await guider.DitherAsync(3, false, new SettleSettings(1.5, 1, 5));

        Assert.Contains("guide", server.Methods);
        Assert.Contains("dither", server.Methods);
    }
}
