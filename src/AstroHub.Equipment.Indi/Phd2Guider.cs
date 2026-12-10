// Licensed under the Mozilla Public License 2.0.
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AstroHub.Equipment;

namespace AstroHub.Equipment.Indi;

/// <summary>
/// Client for the PHD2 event-server protocol (line-delimited JSON-RPC over TCP, default port 4400).
/// This is an independent, clean-room implementation written from the public PHD2 protocol; it also
/// drives any server that speaks the same protocol. It does not reuse any ASIAIR code and never
/// touches licensing or client verification.
/// </summary>
public sealed class Phd2Guider : IGuider, IAsyncDisposable
{
    private readonly string _host;
    private readonly int _port;
    private TcpClient? _tcp;
    private Stream? _stream;
    private Task? _readLoop;
    private CancellationTokenSource? _cts;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private int _id;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private volatile TaskCompletionSource<bool>? _settleDone;
    private volatile bool _disposing;

    public Phd2Guider(string host = "localhost", int port = 4400, string? name = null)
    {
        _host = host; _port = port; Name = name ?? $"PHD2 ({host}:{port})";
    }

    public string Name { get; }
    public bool IsConnected => _tcp?.Connected == true && _readLoop is { IsCompleted: false };
    public GuiderState State { get; private set; } = GuiderState.Unknown;
    public GuideStats? Stats { get; private set; }
    public TimeSpan CommandTimeout { get; set; } = TimeSpan.FromSeconds(30);
    public event Action<string>? Event;

    public async Task ConnectAsync(CancellationToken token = default)
    {
        _tcp = new TcpClient { NoDelay = true };
        await _tcp.ConnectAsync(_host, _port, token);
        _stream = _tcp.GetStream();
        _cts = new CancellationTokenSource();
        _readLoop = Task.Run(() => ReadLoopAsync(_stream, _cts.Token));
        // PHD2 needs its equipment "connected" before guiding; harmless if already so.
        try { await CallAsync("set_connected", new object[] { true }, token); } catch { /* some servers omit this */ }
        try { State = MapState(await GetAppStateAsync(token)); } catch { State = GuiderState.Unknown; }
    }

    public async Task DisconnectAsync(CancellationToken token = default)
    {
        _disposing = true;
        if (_cts != null) await _cts.CancelAsync();
        _tcp?.Close();
        State = GuiderState.Stopped;
    }

    public async Task<string> GetAppStateAsync(CancellationToken token = default)
    {
        var r = await CallAsync("get_app_state", null, token);
        return r.ValueKind == JsonValueKind.String ? r.GetString() ?? "" : "";
    }

    public async Task StartGuidingAsync(SettleSettings settle, bool recalibrate = false, CancellationToken token = default)
    {
        var settleObj = new { pixels = settle.Pixels, time = settle.TimeSeconds, timeout = settle.TimeoutSeconds };
        var armed = ArmSettle();
        // PHD2 "guide": [settle, recalibrate, roi?]. Starts looping, auto-selects a star, calibrates if needed.
        await CallAsync("guide", new object[] { settleObj, recalibrate }, token);
        State = GuiderState.Calibrating;
        await WaitForSettleAsync(armed, TimeSpan.FromSeconds(settle.TimeoutSeconds) + CommandTimeout, token);
        State = GuiderState.Guiding;
    }

    public async Task DitherAsync(double pixels, bool raOnly, SettleSettings settle, CancellationToken token = default)
    {
        var settleObj = new { pixels = settle.Pixels, time = settle.TimeSeconds, timeout = settle.TimeoutSeconds };
        var armed = ArmSettle();
        await CallAsync("dither", new object[] { pixels, raOnly, settleObj }, token);
        await WaitForSettleAsync(armed, TimeSpan.FromSeconds(settle.TimeoutSeconds) + CommandTimeout, token);
    }

    public Task StopGuidingAsync(CancellationToken token = default) => CallAsync("stop_capture", null, token).ContinueWith(_ => State = GuiderState.Stopped, token);

    // ---- settle tracking: SettleDone (or a failed SettleDone) resolves the armed waiter ----
    private TaskCompletionSource<bool> ArmSettle()
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _settleDone = tcs;
        return tcs;
    }

    private async Task WaitForSettleAsync(TaskCompletionSource<bool> armed, TimeSpan timeout, CancellationToken token)
    {
        try { await armed.Task.WaitAsync(timeout, token); }
        catch (TimeoutException) { throw new TimeoutException("Le guidage ne s'est pas stabilisé dans le délai imparti."); }
        finally { if (ReferenceEquals(_settleDone, armed)) _settleDone = null; }
    }

    // ---- JSON-RPC over the socket ----
    public async Task<JsonElement> CallAsync(string method, object[]? parameters, CancellationToken token = default)
    {
        var id = Interlocked.Increment(ref _id);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        var payload = new Dictionary<string, object?> { ["method"] = method, ["id"] = id };
        if (parameters != null) payload["params"] = parameters;
        var line = JsonSerializer.Serialize(payload) + "\r\n";
        await SendRawAsync(line, token);
        try { return await tcs.Task.WaitAsync(CommandTimeout, token); }
        catch (TimeoutException) { throw new TimeoutException($"PHD2 : pas de réponse à « {method} » en {CommandTimeout.TotalSeconds:0} s"); }
        finally { _pending.TryRemove(id, out _); }
    }

    private async Task SendRawAsync(string line, CancellationToken token)
    {
        var stream = _stream ?? throw new InvalidOperationException("Guider non connecté.");
        var bytes = Encoding.UTF8.GetBytes(line);
        await _writeLock.WaitAsync(token);
        try { await stream.WriteAsync(bytes, token); await stream.FlushAsync(token); }
        finally { _writeLock.Release(); }
    }

    private async Task ReadLoopAsync(Stream stream, CancellationToken token)
    {
        var buffer = new byte[16 * 1024];
        var sb = new StringBuilder();
        try
        {
            while (!token.IsCancellationRequested)
            {
                var n = await stream.ReadAsync(buffer, token);
                if (n == 0) break;
                sb.Append(Encoding.UTF8.GetString(buffer, 0, n));
                int nl;
                while ((nl = IndexOfNewline(sb)) >= 0)
                {
                    var line = sb.ToString(0, nl).TrimEnd('\r');
                    sb.Remove(0, nl + 1);
                    if (line.Length > 0) Handle(line);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch { /* socket closed */ }
    }

    private static int IndexOfNewline(StringBuilder sb)
    {
        for (var i = 0; i < sb.Length; i++) if (sb[i] == '\n') return i;
        return -1;
    }

    private void Handle(string line)
    {
        JsonDocument doc;
        try { doc = JsonDocument.Parse(line); } catch { return; }
        var root = doc.RootElement;
        // A response carries "id"; an event carries "Event".
        if (root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && _pending.TryGetValue(idEl.GetInt32(), out var tcs))
        {
            if (root.TryGetProperty("error", out var err))
                tcs.TrySetException(new InvalidOperationException("PHD2 : " + (err.TryGetProperty("message", out var m) ? m.GetString() : err.ToString())));
            else tcs.TrySetResult(root.TryGetProperty("result", out var res) ? res.Clone() : default);
            return;
        }
        if (!root.TryGetProperty("Event", out var evEl)) return;
        var ev = evEl.GetString() ?? "";
        Event?.Invoke(ev);
        switch (ev)
        {
            case "AppState": State = MapState(root.TryGetProperty("State", out var s) ? s.GetString() ?? "" : ""); break;
            case "StartCalibration": State = GuiderState.Calibrating; break;
            case "StartGuiding": case "GuideStep": State = GuiderState.Guiding; UpdateStats(root); break;
            case "GuidingStopped": State = GuiderState.Stopped; break;
            case "Paused": State = GuiderState.Paused; break;
            case "StarLost": State = GuiderState.LostLock; break;
            case "LoopingExposures": if (State != GuiderState.Guiding) State = GuiderState.Looping; break;
            case "SettleDone":
                var ok = !root.TryGetProperty("status", out var st) || st.GetInt32() == 0;
                var waiter = _settleDone;
                if (ok) waiter?.TrySetResult(true);
                else waiter?.TrySetException(new InvalidOperationException(root.TryGetProperty("error", out var se) ? se.GetString() ?? "settle failed" : "settle failed"));
                break;
        }
    }

    private void UpdateStats(JsonElement step)
    {
        double Get(string k) => step.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
        var ra = Get("RADistanceRaw"); var dec = Get("DECDistanceRaw");
        var prev = Stats;
        var steps = (prev?.Steps ?? 0) + 1;
        // Exponential moving RMS so a new client sees a stable figure quickly.
        double Rms(double? old, double x) { var o = old ?? Math.Abs(x); return Math.Sqrt(0.9 * o * o + 0.1 * x * x); }
        Stats = new GuideStats(Rms(prev?.RaRms, ra), Rms(prev?.DecRms, dec), Rms(prev?.TotalRms, Math.Sqrt(ra * ra + dec * dec)), prev?.PixelScale, steps);
    }

    private static GuiderState MapState(string s) => s switch
    {
        "Stopped" => GuiderState.Stopped,
        "Selected" => GuiderState.Selected,
        "Calibrating" => GuiderState.Calibrating,
        "Guiding" => GuiderState.Guiding,
        "LostLock" => GuiderState.LostLock,
        "Paused" => GuiderState.Paused,
        "Looping" => GuiderState.Looping,
        _ => GuiderState.Unknown,
    };

    public async ValueTask DisposeAsync()
    {
        _disposing = true;
        try { if (_cts != null) await _cts.CancelAsync(); } catch { }
        if (_readLoop != null) { try { await _readLoop; } catch { } }
        _tcp?.Dispose();
    }
}
