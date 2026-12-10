using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using AstroHub.Equipment;
using AstroHub.Equipment.Indi;

namespace AstroHub.Tests;

public class IndiFrameSplitterTests
{
    [Fact]
    public void Splits_elements_across_chunks_and_ignores_declarations()
    {
        var s = new IndiFrameSplitter();
        var input = "<?xml version=\"1.0\"?>\n<defNumberVector device=\"A\" name=\"N\" label=\"a > b\"><defNumber name=\"x\">1</defNumber></defNumberVector>\n<getProperties version=\"1.7\"/><message device=\"A\" message=\"hi\"/>";
        var frames = new List<string>();
        foreach (var chunk in input.Chunk(7)) frames.AddRange(s.Feed(new string(chunk).AsMemory()));

        Assert.Equal(3, frames.Count);
        Assert.StartsWith("<defNumberVector", frames[0]);
        Assert.EndsWith("</defNumberVector>", frames[0]);
        Assert.Equal("<getProperties version=\"1.7\"/>", frames[1]);
        Assert.StartsWith("<message", frames[2]);
    }

    [Theory]
    [InlineData("5:35:17.3", 5.588138)]
    [InlineData("-5 23 28", -5.391111)]
    [InlineData("12.5", 12.5)]
    public void Parses_sexagesimal_numbers(string text, double expected) =>
        Assert.Equal(expected, IndiNumber.Parse(text), 5);
}

/// <summary>A tiny fake indiserver: one CCD, one telescope, scripted replies.</summary>
internal sealed class FakeIndiServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public List<string> Received { get; } = new();
    public byte[] Image { get; } = Encoding.ASCII.GetBytes("SIMPLE  =                    T / fake FITS".PadRight(2880));

    public FakeIndiServer Start() { _listener.Start(); _loop = Task.Run(ServeAsync); return this; }

    private async Task ServeAsync()
    {
        using var tcp = await _listener.AcceptTcpClientAsync(_cts.Token);
        var stream = tcp.GetStream();
        var splitter = new IndiFrameSplitter();
        var buffer = new byte[8192];
        async Task Send(string xml) { var b = Encoding.UTF8.GetBytes(xml + "\n"); await stream.WriteAsync(b, _cts.Token); }

        while (!_cts.IsCancellationRequested)
        {
            var n = await stream.ReadAsync(buffer, _cts.Token);
            if (n == 0) return;
            foreach (var frame in splitter.Feed(Encoding.UTF8.GetString(buffer, 0, n).AsMemory()))
            {
                lock (Received) Received.Add(frame);
                if (frame.StartsWith("<getProperties"))
                {
                    foreach (var dev in new[] { "CCD Simulator", "Telescope Simulator" })
                        await Send($"<defSwitchVector device=\"{dev}\" name=\"CONNECTION\" state=\"Idle\" perm=\"rw\" rule=\"OneOfMany\"><defSwitch name=\"CONNECT\">Off</defSwitch><defSwitch name=\"DISCONNECT\">On</defSwitch></defSwitchVector>");
                    await Send("<defNumberVector device=\"CCD Simulator\" name=\"CCD_EXPOSURE\" state=\"Idle\" perm=\"rw\"><defNumber name=\"CCD_EXPOSURE_VALUE\">1</defNumber></defNumberVector>");
                    await Send("<defBLOBVector device=\"CCD Simulator\" name=\"CCD1\" state=\"Idle\" perm=\"ro\"><defBLOB name=\"CCD1\"/></defBLOBVector>");
                    await Send("<defNumberVector device=\"Telescope Simulator\" name=\"EQUATORIAL_EOD_COORD\" state=\"Idle\" perm=\"rw\"><defNumber name=\"RA\">0:00:00</defNumber><defNumber name=\"DEC\">0:00:00</defNumber></defNumberVector>");
                    await Send("<defSwitchVector device=\"Telescope Simulator\" name=\"TELESCOPE_PARK\" state=\"Ok\" perm=\"rw\" rule=\"OneOfMany\"><defSwitch name=\"PARK\">On</defSwitch><defSwitch name=\"UNPARK\">Off</defSwitch></defSwitchVector>");
                }
                else if (frame.Contains("name=\"CONNECTION\"") && frame.StartsWith("<newSwitchVector"))
                {
                    var dev = Regex.Match(frame, "device=\"([^\"]+)\"").Groups[1].Value;
                    await Send($"<setSwitchVector device=\"{dev}\" name=\"CONNECTION\" state=\"Busy\"><oneSwitch name=\"CONNECT\">On</oneSwitch><oneSwitch name=\"DISCONNECT\">Off</oneSwitch></setSwitchVector>");
                    await Send($"<setSwitchVector device=\"{dev}\" name=\"CONNECTION\" state=\"Ok\"><oneSwitch name=\"CONNECT\">On</oneSwitch><oneSwitch name=\"DISCONNECT\">Off</oneSwitch></setSwitchVector>");
                }
                else if (frame.Contains("name=\"CCD_EXPOSURE\""))
                {
                    await Send("<setNumberVector device=\"CCD Simulator\" name=\"CCD_EXPOSURE\" state=\"Busy\"><oneNumber name=\"CCD_EXPOSURE_VALUE\">0.5</oneNumber></setNumberVector>");
                    await Task.Delay(100);
                    var b64 = Convert.ToBase64String(Image);
                    // split base64 over lines like real drivers do
                    var wrapped = string.Join("\n", b64.Chunk(72).Select(c => new string(c)));
                    await Send($"<setBLOBVector device=\"CCD Simulator\" name=\"CCD1\" state=\"Ok\"><oneBLOB name=\"CCD1\" size=\"{Image.Length}\" format=\".fits\">\n{wrapped}\n</oneBLOB></setBLOBVector>");
                    await Send("<setNumberVector device=\"CCD Simulator\" name=\"CCD_EXPOSURE\" state=\"Ok\"><oneNumber name=\"CCD_EXPOSURE_VALUE\">0</oneNumber></setNumberVector>");
                }
                else if (frame.Contains("name=\"TELESCOPE_PARK\""))
                {
                    await Send("<setSwitchVector device=\"Telescope Simulator\" name=\"TELESCOPE_PARK\" state=\"Ok\"><oneSwitch name=\"PARK\">Off</oneSwitch><oneSwitch name=\"UNPARK\">On</oneSwitch></setSwitchVector>");
                }
                else if (frame.Contains("name=\"EQUATORIAL_EOD_COORD\""))
                {
                    var ra = Regex.Match(frame, "name=\"RA\">([^<]+)<").Groups[1].Value;
                    var dec = Regex.Match(frame, "name=\"DEC\">([^<]+)<").Groups[1].Value;
                    await Send("<setNumberVector device=\"Telescope Simulator\" name=\"EQUATORIAL_EOD_COORD\" state=\"Busy\"><oneNumber name=\"RA\">1</oneNumber><oneNumber name=\"DEC\">1</oneNumber></setNumberVector>");
                    await Task.Delay(100);
                    await Send($"<setNumberVector device=\"Telescope Simulator\" name=\"EQUATORIAL_EOD_COORD\" state=\"Ok\"><oneNumber name=\"RA\">{ra}</oneNumber><oneNumber name=\"DEC\">{dec}</oneNumber></setNumberVector>");
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        _listener.Stop();
        if (_loop != null) { try { await _loop; } catch { } }
    }
}

public class IndiClientTests
{
    [Fact]
    public async Task Camera_exposure_returns_the_blob()
    {
        await using var server = new FakeIndiServer().Start();
        await using var client = new IndiClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        var camera = new IndiCamera(client, "CCD Simulator") { CommandTimeout = TimeSpan.FromSeconds(5) };

        await camera.ConnectAsync();
        var frame = await camera.ExposeAsync(new ExposureRequest(0.5));

        Assert.True(camera.IsConnected);
        Assert.Equal(".fits", frame.Format);
        Assert.Equal(server.Image, frame.Data);
        Assert.Contains(server.Received, f => f.StartsWith("<enableBLOB") && f.Contains("Also"));
    }

    [Fact]
    public async Task Mount_unparks_then_slews_and_waits_for_completion()
    {
        await using var server = new FakeIndiServer().Start();
        await using var client = new IndiClient();
        await client.ConnectAsync("127.0.0.1", server.Port);
        var mount = new IndiMount(client, "Telescope Simulator") { CommandTimeout = TimeSpan.FromSeconds(5) };

        await mount.ConnectAsync();
        await mount.SlewAsync(new EquatorialCoordinates(5.5881, -5.3911));
        var pos = await mount.GetCoordinatesAsync();

        Assert.Equal(5.5881, pos.RaHours, 4);
        Assert.Equal(-5.3911, pos.DecDegrees, 4);
        var unparkIndex = server.Received.FindIndex(f => f.Contains("TELESCOPE_PARK"));
        var slewIndex = server.Received.FindIndex(f => f.Contains("newNumberVector") && f.Contains("EQUATORIAL_EOD_COORD"));
        Assert.True(unparkIndex >= 0 && unparkIndex < slewIndex);
    }
}

/// <summary>Runs only when ASTROHUB_INDI=host:port points at a real indiserver with the simulators.</summary>
public sealed class IndiFactAttribute : FactAttribute
{
    public IndiFactAttribute()
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ASTROHUB_INDI")))
            Skip = "Set ASTROHUB_INDI=localhost:7624 with 'indiserver indi_simulator_ccd indi_simulator_telescope' running.";
    }
}

public class RealIndiSimulatorTests
{
    [IndiFact]
    public async Task Exposes_and_slews_with_the_official_simulators()
    {
        var parts = Environment.GetEnvironmentVariable("ASTROHUB_INDI")!.Split(':');
        await using var client = new IndiClient();
        await client.ConnectAsync(parts[0], parts.Length > 1 ? int.Parse(parts[1]) : 7624);

        var mount = new IndiMount(client, "Telescope Simulator");
        await mount.ConnectAsync();
        await mount.SlewAsync(new EquatorialCoordinates(5.5881, -5.3911));
        var pos = await mount.GetCoordinatesAsync();
        Assert.InRange(pos.RaHours, 5.55, 5.63);

        var camera = new IndiCamera(client, "CCD Simulator");
        await camera.ConnectAsync();
        var frame = await camera.ExposeAsync(new ExposureRequest(1));
        Assert.Equal(".fits", frame.Format);
        Assert.StartsWith("SIMPLE", Encoding.ASCII.GetString(frame.Data, 0, 6));
    }
}

public class RealIndiCameraTests
{
    /// <summary>Set ASTROHUB_INDI=host:port and ASTROHUB_INDI_CAMERA="ZWO ASI482MC" to expose a real camera.</summary>
    [Fact]
    public async Task Exposes_a_real_camera_when_configured()
    {
        var server = Environment.GetEnvironmentVariable("ASTROHUB_INDI");
        var name = Environment.GetEnvironmentVariable("ASTROHUB_INDI_CAMERA");
        if (server is null || name is null) return;
        var parts = server.Split(':');
        await using var client = new IndiClient();
        var log = new List<string>();
        client.MessageReceived += m => log.Add(m.Text);
        await client.ConnectAsync(parts[0], parts.Length > 1 ? int.Parse(parts[1]) : 7624);
        var camera = new IndiCamera(client, name);
        await camera.ConnectAsync();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var frame = await camera.ExposeAsync(new ExposureRequest(0.5));
        Console.WriteLine($"frame {frame.Data.Length} bytes in {sw.ElapsedMilliseconds} ms; messages: {string.Join(" | ", log)}");
        Assert.StartsWith("SIMPLE", Encoding.ASCII.GetString(frame.Data, 0, 6));
    }
}
