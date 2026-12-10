// Licensed under the Mozilla Public License 2.0.
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Xml.Linq;

namespace AstroHub.Equipment.Indi;

/// <summary>
/// Minimal INDI client (protocol 1.7, XML over TCP, default port 7624). Works with indiserver
/// and with INDIGO servers that speak the legacy XML protocol.
/// </summary>
public sealed class IndiClient : IAsyncDisposable
{
    private readonly ConcurrentDictionary<(string Device, string Name), IndiProperty> _properties = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private TcpClient? _tcp;
    private Stream? _stream;
    private Task? _readLoop;
    private CancellationTokenSource? _cts;
    private volatile bool _disposing;

    public event Action<IndiProperty>? PropertyDefined;
    public event Action<IndiProperty>? PropertyUpdated;
    public event Action<string, string?>? PropertyDeleted;
    public event Action<IndiMessage>? MessageReceived;
    public event Action<Exception?>? Disconnected;

    public bool IsConnected => _tcp?.Connected == true && _readLoop is { IsCompleted: false };
    public IEnumerable<IndiProperty> Properties => _properties.Values;
    public IEnumerable<string> Devices => _properties.Keys.Select(k => k.Device).Distinct();

    public async Task ConnectAsync(string host = "localhost", int port = 7624, CancellationToken token = default)
    {
        _tcp = new TcpClient { NoDelay = true };
        await _tcp.ConnectAsync(host, port, token);
        _stream = _tcp.GetStream();
        _cts = new CancellationTokenSource();
        _readLoop = Task.Run(() => ReadLoopAsync(_stream, _cts.Token));
        await SendAsync("<getProperties version=\"1.7\"/>", token);
    }

    /// <summary>Connection from an arbitrary stream (used by tests).</summary>
    public async Task ConnectAsync(Stream stream, CancellationToken token = default)
    {
        _stream = stream;
        _cts = new CancellationTokenSource();
        _readLoop = Task.Run(() => ReadLoopAsync(stream, _cts.Token));
        await SendAsync("<getProperties version=\"1.7\"/>", token);
    }

    /// <summary>INDI DRIVER_INTERFACE bit mask of a device (0 when unknown).</summary>
    public IndiInterface InterfaceOf(string device)
    {
        var info = GetProperty(device, "DRIVER_INFO");
        if (info != null && info.Elements.TryGetValue("DRIVER_INTERFACE", out var v) && int.TryParse(v, out var mask)) return (IndiInterface)mask;
        return IndiInterface.General;
    }

    public string? DriverExecOf(string device) =>
        GetProperty(device, "DRIVER_INFO") is { } info && info.Elements.TryGetValue("DRIVER_EXEC", out var e) ? e : null;

    public IndiProperty? GetProperty(string device, string name) =>
        _properties.TryGetValue((device, name), out var p) ? p : null;

    // ---------------------------------------------------------------- waiting helpers

    public async Task<IndiProperty> WaitForPropertyAsync(string device, string name, TimeSpan timeout, CancellationToken token = default)
    {
        var tcs = new TaskCompletionSource<IndiProperty>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(IndiProperty p) { if (p.Device == device && p.Name == name) tcs.TrySetResult(p); }
        PropertyDefined += Handler;
        try
        {
            if (GetProperty(device, name) is { } existing) return existing;
            return await tcs.Task.WaitAsync(timeout, token);
        }
        catch (TimeoutException) { throw new TimeoutException($"INDI property {device}.{name} did not appear within {timeout.TotalSeconds:0} s"); }
        finally { PropertyDefined -= Handler; }
    }

    /// <summary>
    /// Sends <paramref name="send"/> then waits for the first update of the property that
    /// satisfies <paramref name="done"/>. Alert state raises an exception.
    /// </summary>
    public async Task<IndiProperty> SendAndWaitAsync(string device, string name, Func<CancellationToken, Task> send,
        Func<IndiProperty, bool> done, TimeSpan timeout, CancellationToken token = default)
    {
        var tcs = new TaskCompletionSource<IndiProperty>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(IndiProperty p)
        {
            if (p.Device != device || p.Name != name) return;
            if (p.State == IndiState.Alert) tcs.TrySetException(new IndiException($"{device}.{name} went to Alert"));
            else if (done(p)) tcs.TrySetResult(p);
        }
        PropertyUpdated += Handler;
        try
        {
            await send(token);
            return await tcs.Task.WaitAsync(timeout, token);
        }
        catch (TimeoutException) { throw new TimeoutException($"{device}.{name}: no completion within {timeout.TotalSeconds:0} s"); }
        finally { PropertyUpdated -= Handler; }
    }

    // ---------------------------------------------------------------- commands

    public Task EnableBlobAsync(string device, string mode = "Also", CancellationToken token = default) =>
        SendAsync($"<enableBLOB device=\"{Esc(device)}\">{mode}</enableBLOB>", token);

    public Task SetSwitchAsync(string device, string name, IReadOnlyDictionary<string, bool> values, CancellationToken token = default)
    {
        var sb = new StringBuilder($"<newSwitchVector device=\"{Esc(device)}\" name=\"{Esc(name)}\">");
        foreach (var (k, v) in values) sb.Append($"<oneSwitch name=\"{Esc(k)}\">{(v ? "On" : "Off")}</oneSwitch>");
        return SendAsync(sb.Append("</newSwitchVector>").ToString(), token);
    }

    public Task SetNumberAsync(string device, string name, IReadOnlyDictionary<string, double> values, CancellationToken token = default)
    {
        var sb = new StringBuilder($"<newNumberVector device=\"{Esc(device)}\" name=\"{Esc(name)}\">");
        foreach (var (k, v) in values) sb.Append($"<oneNumber name=\"{Esc(k)}\">{IndiNumber.Format(v)}</oneNumber>");
        return SendAsync(sb.Append("</newNumberVector>").ToString(), token);
    }

    public Task SetTextAsync(string device, string name, IReadOnlyDictionary<string, string> values, CancellationToken token = default)
    {
        var sb = new StringBuilder($"<newTextVector device=\"{Esc(device)}\" name=\"{Esc(name)}\">");
        foreach (var (k, v) in values) sb.Append($"<oneText name=\"{Esc(k)}\">{Esc(v)}</oneText>");
        return SendAsync(sb.Append("</newTextVector>").ToString(), token);
    }

    /// <summary>Connects a driver through the standard CONNECTION switch and waits for it.</summary>
    public async Task ConnectDeviceAsync(string device, TimeSpan timeout, CancellationToken token = default)
    {
        var connection = await WaitForPropertyAsync(device, "CONNECTION", timeout, token);
        if (connection.IsOn("CONNECT") && connection.State == IndiState.Ok) return;
        await SendAndWaitAsync(device, "CONNECTION",
            t => SetSwitchAsync(device, "CONNECTION", new Dictionary<string, bool> { ["CONNECT"] = true, ["DISCONNECT"] = false }, t),
            p => p.IsOn("CONNECT") && p.State == IndiState.Ok, timeout, token);
    }

    public async Task SendAsync(string xml, CancellationToken token = default)
    {
        var stream = _stream ?? throw new InvalidOperationException("INDI client is not connected");
        var bytes = Encoding.UTF8.GetBytes(xml + "\n");
        await _writeLock.WaitAsync(token);
        try { await stream.WriteAsync(bytes, token); await stream.FlushAsync(token); }
        finally { _writeLock.Release(); }
    }

    // ---------------------------------------------------------------- reading

    private async Task ReadLoopAsync(Stream stream, CancellationToken token)
    {
        Exception? error = null;
        try
        {
            var decoder = Encoding.UTF8.GetDecoder();
            var splitter = new IndiFrameSplitter();
            var bytes = new byte[64 * 1024];
            var chars = new char[Encoding.UTF8.GetMaxCharCount(bytes.Length)];
            while (!token.IsCancellationRequested)
            {
                var n = await stream.ReadAsync(bytes, token);
                if (n == 0) break;
                var count = decoder.GetChars(bytes, 0, n, chars, 0);
                foreach (var frame in splitter.Feed(chars.AsMemory(0, count)))
                {
                    try { Handle(XElement.Parse(frame)); }
                    catch (Exception ex)
                    {
                        MessageReceived?.Invoke(new IndiMessage(null, DateTimeOffset.UtcNow, $"Trame INDI ignorée ({ex.GetType().Name}) : {ex.Message}"));
                    }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { error = ex; }
        if (!_disposing) Disconnected?.Invoke(error);
    }

    internal void Handle(XElement e)
    {
        var tag = e.Name.LocalName;
        var device = (string?)e.Attribute("device") ?? "";
        var name = (string?)e.Attribute("name") ?? "";
        var msg = (string?)e.Attribute("message");
        if (!string.IsNullOrEmpty(msg)) MessageReceived?.Invoke(new IndiMessage(device, DateTimeOffset.UtcNow, msg));

        if (tag.StartsWith("def", StringComparison.Ordinal) && tag.EndsWith("Vector", StringComparison.Ordinal))
        {
            var kind = KindOf(tag[3..^6]);
            var p = new IndiProperty(device, name, kind)
            {
                Label = (string?)e.Attribute("label"), Group = (string?)e.Attribute("group"),
                Permission = (string?)e.Attribute("perm"), Rule = (string?)e.Attribute("rule"),
                State = StateOf((string?)e.Attribute("state")),
            };
            foreach (var child in e.Elements()) p.Elements[(string?)child.Attribute("name") ?? ""] = child.Value.Trim();
            _properties[(device, name)] = p;
            PropertyDefined?.Invoke(p);
        }
        else if (tag.StartsWith("set", StringComparison.Ordinal) && tag.EndsWith("Vector", StringComparison.Ordinal))
        {
            if (!_properties.TryGetValue((device, name), out var p))
            {
                p = new IndiProperty(device, name, KindOf(tag[3..^6]));
                _properties[(device, name)] = p;
            }
            if (e.Attribute("state") is { } st) p.State = StateOf(st.Value);
            foreach (var child in e.Elements())
            {
                var el = (string?)child.Attribute("name") ?? "";
                if (child.Name.LocalName == "oneBLOB")
                {
                    var format = (string?)child.Attribute("format") ?? "";
                    var size = (int?)child.Attribute("size") ?? 0;
                    var data = size == 0 ? Array.Empty<byte>() : Convert.FromBase64String(child.Value);
                    if (format.EndsWith(".z", StringComparison.Ordinal))
                        throw new IndiException("Compressed BLOBs (.z) are not supported yet; disable compression in the driver.");
                    p.Blobs[el] = (data, format);
                    p.Elements[el] = $"<{data.Length} bytes {format}>";
                }
                else p.Elements[el] = child.Value.Trim();
            }
            PropertyUpdated?.Invoke(p);
        }
        else if (tag == "delProperty")
        {
            if (string.IsNullOrEmpty(name))
                foreach (var k in _properties.Keys.Where(k => k.Device == device).ToList()) _properties.TryRemove(k, out _);
            else _properties.TryRemove((device, name), out _);
            PropertyDeleted?.Invoke(device, string.IsNullOrEmpty(name) ? null : name);
        }
    }

    private static IndiPropertyKind KindOf(string s) => s switch
    {
        "Text" => IndiPropertyKind.Text, "Number" => IndiPropertyKind.Number, "Switch" => IndiPropertyKind.Switch,
        "Light" => IndiPropertyKind.Light, "BLOB" => IndiPropertyKind.Blob,
        _ => throw new IndiException($"Unknown INDI vector type '{s}'"),
    };

    private static IndiState StateOf(string? s) => s switch
    {
        "Ok" => IndiState.Ok, "Busy" => IndiState.Busy, "Alert" => IndiState.Alert, _ => IndiState.Idle,
    };

    private static string Esc(string s) => SecurityElement.Escape(s) ?? "";

    public async ValueTask DisposeAsync()
    {
        _disposing = true;
        _cts?.Cancel();
        _tcp?.Dispose();
        if (_stream != null) await _stream.DisposeAsync();
        if (_readLoop != null) { try { await _readLoop; } catch { } }
    }
}

public sealed class IndiException(string message) : Exception(message);

[Flags]
public enum IndiInterface
{
    General = 0, Telescope = 1, Ccd = 2, Guider = 4, Focuser = 8, Filter = 16, Dome = 32, Gps = 64, Weather = 128,
    AdaptiveOptics = 256, DustCap = 512, LightBox = 1024, Detector = 2048, Rotator = 4096, Spectrograph = 8192, Correlator = 16384, Aux = 32768,
}
