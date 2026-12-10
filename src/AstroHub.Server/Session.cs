// Licensed under the Mozilla Public License 2.0.
using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text.Json;
using AstroHub.Astronomy;
using AstroHub.Equipment;
using AstroHub.Equipment.Indi;
using AstroHub.Equipment.Simulation;
using AstroHub.Sequencer.Conditions;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Entities;
using AstroHub.Sequencer.Execution;
using AstroHub.Sequencer.Items;
using AstroHub.Sequencer.Serialization;
using AstroHub.Server.Imaging;

namespace AstroHub.Server;

public sealed record LatestImage(long Id, byte[] Png, string Device, string Role, double ExposureSeconds, DateTimeOffset Time, ImageStats Stats, string? SavedPath);

public sealed record RoleState(DeviceRole Role, string? Driver, string? Device, bool Connected, string? Error);

/// <summary>
/// The server owns ALL the state (profile, equipment, plans, sequence, run, latest image).
/// Clients only display and send commands; a phone that disconnects never stops the night.
/// </summary>
public sealed class Session : IAsyncDisposable
{
    public static readonly Dictionary<DeviceRole, string> RoleLabels = new()
    {
        [DeviceRole.Main] = "Caméra principale", [DeviceRole.Guide] = "Caméra de guidage", [DeviceRole.Finder] = "Caméra chercheur",
        [DeviceRole.SlitViewer] = "Caméra de fente", [DeviceRole.Mount] = "Monture", [DeviceRole.Focuser] = "Focuser",
        [DeviceRole.FilterWheel] = "Roue à filtres", [DeviceRole.FlatPanel] = "Panneau à flats",
        [DeviceRole.Guider] = "Guidage (PHD2)",
    };

    private readonly HubOptions _options;
    private readonly ILogger<Session> _log;
    private readonly ServerTexts _texts;
    private readonly SequenceEventHub _hub = new();
    private readonly ConcurrentDictionary<WebSocket, SemaphoreSlim> _clients = new();
    private readonly List<SequenceEvent> _journal = new();
    private readonly SemaphoreSlim _equipmentLock = new(1, 1);
    private readonly JsonStore<Profile> _profileStore;
    private readonly JsonStore<PlanBook> _planStore;
    private readonly JsonStore<LayoutBook> _layoutStore;
    private readonly Dictionary<DeviceRole, RoleState> _roleStates = new();
    private readonly IndiServerManager _indiServer;
    private EquipmentRegistry _equipment = new();
    private IndiClient? _indi;
    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private SequenceRunResult? _lastResult;
    private long _imageCounter;
    private string? _equipmentError;
    private string? _activeExposure;
    private IPlateSolver _solver = new ExternalPlateSolver();
    /// <summary>Last plate-solve result, surfaced in the status for the cockpit UI.</summary>
    public SolveResult? LastSolve { get; private set; }
    private int _reconnecting;

    public Session(HubOptions options, ILogger<Session> log, ServerTexts? texts = null)
    {
        _options = options;
        _log = log;
        _texts = texts ?? new ServerTexts(Path.Combine(AppContext.BaseDirectory, "wwwroot", "i18n"));
        Directory.CreateDirectory(options.DataFolder);
        _profileStore = new JsonStore<Profile>(Path.Combine(options.DataFolder, "profile.json"), () => Profile.Default(options));
        _planStore = new JsonStore<PlanBook>(Path.Combine(options.DataFolder, "plans.json"), () => new PlanBook());
        Profile = _profileStore.Load();
        if (options.Simulated) Profile.Mode = "sim";
        Plans = _planStore.Load();
        _layoutStore = new JsonStore<LayoutBook>(Path.Combine(options.DataFolder, "layouts.json"), () => new LayoutBook());
        Layout = _layoutStore.Load().Normalized();
        Captures = new CaptureIndex(CapturesPath);
        _indiServer = new IndiServerManager(Profile.IndiPort);
        _indiServer.Log += line => _log.LogDebug("indiserver: {Line}", line);
        Registry = SequenceEntityRegistry.CreateDefault().RegisterAssembly(typeof(TakeExposure).Assembly);
        Serializer = new SequenceSerializer(Registry);
        Sequence = LoadOrSample();
        _hub.Published += OnEvent;
    }

    public SequenceEntityRegistry Registry { get; }
    public SequenceSerializer Serializer { get; }
    public SequenceContainer Sequence { get; private set; }
    public Profile Profile { get; private set; }
    public PlanBook Plans { get; private set; }
    public LatestImage? Latest { get; private set; }
    /// <summary>Historique des images (poses enregistrées + derniers aperçus).</summary>
    public CaptureIndex Captures { get; }
    /// <summary>Disposition enregistrée du tableau de bord (listes nulles = disposition d'usine).</summary>
    public LayoutBook Layout { get; private set; }

    /// <summary>Enregistre la disposition (version normalisée) et la diffuse à tous les écrans.</summary>
    public async Task<LayoutBook> SaveLayoutAsync(LayoutBook book)
    {
        var clean = book.Normalized();
        _layoutStore.Save(clean);
        Layout = clean;
        await BroadcastAsync(new { type = "layout", layout = clean });
        return clean;
    }
    public bool IsRunning => _runTask is { IsCompleted: false };
    public Observer Observer => Profile.Observer.ToObserver();

    // ------------------------------------------------------------------ profile

    public async Task UpdateProfileAsync(Profile profile, bool reconnect)
    {
        if (IsRunning && reconnect) throw Fail(MessageCodes.ErrorEquipmentLocked);
        Profile = profile;
        _profileStore.Save(profile);
        if (reconnect) await ConnectEquipmentAsync();
        else await BroadcastStatusAsync();
    }

    /// <summary>
    /// Change seulement la langue. Relit le profil enregistré plutôt que celui en mémoire :
    /// en simulation, le mode "sim" forcé en mémoire ne doit jamais être écrit sur disque.
    /// </summary>
    public async Task SetLanguageAsync(string language)
    {
        if (language is not ("fr" or "en")) throw Fail(MessageCodes.ErrorUnknownLanguage, ("language", language));
        var saved = _profileStore.Load();
        saved.Language = language;
        _profileStore.Save(saved);
        Profile.Language = language;
        await BroadcastStatusAsync();
    }

    public IReadOnlyList<IndiDriverInfo> Drivers() => IndiDriverCatalog.Load();

    /// <summary>INDI devices currently announced by the server, with the roles they can play.</summary>
    public IEnumerable<object> IndiDevices()
    {
        var client = _indi;
        if (client == null) yield break;
        foreach (var device in client.Devices.OrderBy(d => d))
        {
            var mask = client.InterfaceOf(device);
            yield return new { name = device, driver = client.DriverExecOf(device), interfaces = mask.ToString(), roles = RolesFor(mask), connected = client.GetProperty(device, "CONNECTION")?.IsOn("CONNECT") == true };
        }
    }

    private static List<DeviceRole> RolesFor(IndiInterface mask)
    {
        var roles = new List<DeviceRole>();
        if (mask.HasFlag(IndiInterface.Ccd)) roles.AddRange(DeviceRoles.Cameras);
        if (mask.HasFlag(IndiInterface.Telescope)) roles.Add(DeviceRole.Mount);
        if (mask.HasFlag(IndiInterface.Focuser)) roles.Add(DeviceRole.Focuser);
        if (mask.HasFlag(IndiInterface.Filter)) roles.Add(DeviceRole.FilterWheel);
        if (mask.HasFlag(IndiInterface.LightBox) || mask.HasFlag(IndiInterface.DustCap)) roles.Add(DeviceRole.FlatPanel);
        return roles;
    }

    // ------------------------------------------------------------------ equipment

    public async Task ConnectEquipmentAsync(CancellationToken token = default)
    {
        await _equipmentLock.WaitAsync(token);
        try
        {
            _equipmentError = null;
            _roleStates.Clear();
            if (_indi != null) { var old = _indi; _indi = null; await old.DisposeAsync(); }
            var registry = new EquipmentRegistry();

            if (Profile.Mode == "sim") ConnectSimulated(registry);
            else await ConnectIndiAsync(registry, token);

            // The guider is independent of INDI: a PHD2/compatible event server, or a simulated one.
            if (Profile.Guider.IsSet)
                registry.Set(DeviceRole.Guider, new Phd2Guider(Profile.Guider.Host, Profile.Guider.Port));
            else if (Profile.Mode == "sim")
                registry.Set(DeviceRole.Guider, new SimulatedGuider());

            // Plate solver: in simulation, answer from the simulated mount's true pointing; otherwise ASTAP/astrometry.net.
            _solver = Profile.Mode == "sim"
                ? new SimulatedPlateSolver(() => (registry.Mount as SimulatedMount)?.TrueSky)
                : new ExternalPlateSolver();

            foreach (var (role, device) in registry.Assigned.ToList())
            {
                try
                {
                    // Always run ConnectAsync: drivers such as ZWO connect themselves at startup, but the
                    // client-side setup (BLOB reception, upload mode) still has to be done for this connection.
                    await device.ConnectAsync(token);
                    _roleStates[role] = _roleStates.GetValueOrDefault(role, new RoleState(role, null, device.Name, true, null)) with { Device = device.Name, Connected = true, Error = null };
                }
                catch (Exception ex)
                {
                    _roleStates[role] = new RoleState(role, Profile.Roles.GetValueOrDefault(role)?.Driver, device.Name, false, ex.Message);
                }
            }
            _equipment = registry;
            var ok = _roleStates.Values.Count(r => r.Connected);
            var failed = _roleStates.Values.Where(r => !r.Connected).ToList();
            if (failed.Count > 0) Note("equipment", MessageCodes.EquipmentPartial, SequenceEntityStatus.Failed, ("ok", ok), ("failed", failed.Count));
            else Note("equipment", MessageCodes.EquipmentConnected, SequenceEntityStatus.Running, ("ok", ok));
        }
        catch (Exception ex)
        {
            _equipmentError = ex.Message;
            _log.LogWarning(ex, "Equipment connection failed");
            Note("equipment", MessageCodes.EquipmentFailed, SequenceEntityStatus.Failed, ("error", ex.Message));
            throw;
        }
        finally
        {
            _equipmentLock.Release();
            await BroadcastStatusAsync();
        }
    }

    private void ConnectSimulated(EquipmentRegistry registry)
    {
        registry.Set(DeviceRole.Main, new SimulatedCamera("Main Camera Simulator") { TimeScale = 0.2 })
                .Set(DeviceRole.Guide, new SimulatedCamera("Guide Camera Simulator") { TimeScale = 0.2 })
                .Set(DeviceRole.Finder, new SimulatedCamera("Finder Camera Simulator") { TimeScale = 0.2 })
                .Set(DeviceRole.Mount, new SimulatedMount("Mount Simulator"))
                .Set(DeviceRole.Focuser, new SimulatedFocuser("Focuser Simulator"))
                .Set(DeviceRole.FilterWheel, new SimulatedFilterWheel("Filter Wheel Simulator"))
                .Set(DeviceRole.FlatPanel, new SimulatedFlatPanel("Flat Panel Simulator"));
        foreach (var (role, d) in registry.Assigned) _roleStates[role] = new RoleState(role, "simulation", d.Name, false, null);
    }

    private bool ManagesIndi => Profile.ManageIndiServer && IndiServerManager.Supported && Profile.IndiHost is "localhost" or "127.0.0.1";

    private async Task ConnectIndiAsync(EquipmentRegistry registry, CancellationToken token)
    {
        var roles = Profile.Roles.Where(r => r.Value.IsSet).ToList();

        // 1. Start the drivers ourselves when we own indiserver (Raspberry Pi).
        if (ManagesIndi)
        {
            await _indiServer.StartAsync(token);
            var byDriver = roles.Where(r => !string.IsNullOrWhiteSpace(r.Value.Driver)).GroupBy(r => r.Value.Driver!);
            foreach (var g in byDriver)
            {
                var names = g.Select(r => r.Value.Device).Distinct().ToList();
                if (names.Count <= 1) await _indiServer.StartDriverAsync(g.Key, null, token);
                else foreach (var n in names) await _indiServer.StartDriverAsync(g.Key, n, token); // same driver twice (e.g. two cameras)
            }
        }

        // 2. Connect the INDI client (indiserver may still be starting).
        var client = new IndiClient();
        client.MessageReceived += m => Journal(new SequenceEvent(DateTimeOffset.UtcNow, Guid.Empty, "INDI", m.Device ?? "INDI", SequenceEntityStatus.Running, m.Text));
        client.Disconnected += e => OnIndiLost(client, e);
        Exception? last = null;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            try { await client.ConnectAsync(Profile.IndiHost, Profile.IndiPort, token); last = null; break; }
            catch (Exception ex) when (ex is not OperationCanceledException) { last = ex; await Task.Delay(1000, token); }
        }
        if (last != null) throw Fail(MessageCodes.ErrorIndiUnreachable, ("host", Profile.IndiHost), ("port", Profile.IndiPort.ToString()), ("error", last.Message));
        _indi = client;

        // 3. Resolve each role to an INDI device (named, or the first one with the right interface).
        var used = new HashSet<(string, DeviceRole)>();
        var deadline = DateTime.UtcNow.AddSeconds(10);
        foreach (var (role, cfg) in roles.OrderBy(r => r.Key))
        {
            string? device = null;
            while (DateTime.UtcNow < deadline && device == null)
            {
                device = ResolveDevice(client, role, cfg);
                if (device == null) await Task.Delay(300, token);
            }
            device ??= ResolveDevice(client, role, cfg);
            if (device == null)
            {
                _roleStates[role] = new RoleState(role, cfg.Driver, cfg.Device, false, T(ManagesIndi ? MessageCodes.IndiDeviceMissing : MessageCodes.IndiDeviceMissingDriver));
                continue;
            }
            IDevice instance = role switch
            {
                DeviceRole.Mount => new IndiMount(client, device),
                DeviceRole.Focuser => new IndiFocuser(client, device),
                DeviceRole.FilterWheel => new IndiFilterWheel(client, device),
                DeviceRole.FlatPanel => new IndiFlatPanel(client, device),
                _ => new IndiCamera(client, device),
            };
            registry.Set(role, instance);
            _roleStates[role] = new RoleState(role, cfg.Driver, device, false, null);
        }
    }

    private static string? ResolveDevice(IndiClient client, DeviceRole role, RoleConfig cfg)
    {
        var devices = client.Devices.ToList();
        if (!string.IsNullOrWhiteSpace(cfg.Device) && devices.Contains(cfg.Device)) return cfg.Device;
        var fits = devices.Where(d => RolesFor(client.InterfaceOf(d)).Contains(role)).ToList();
        if (!string.IsNullOrWhiteSpace(cfg.Driver)) fits = fits.Where(d => client.DriverExecOf(d) is null || client.DriverExecOf(d) == cfg.Driver).ToList();
        return string.IsNullOrWhiteSpace(cfg.Device) ? fits.FirstOrDefault() : null;
    }

    private void OnIndiLost(IndiClient client, Exception? error)
    {
        if (!ReferenceEquals(client, _indi)) return; // an old, intentionally closed connection
        var reason = error?.Message ?? "—";
        _equipmentError = T(MessageCodes.IndiLost, new Dictionary<string, object?> { ["error"] = reason });
        Note("indi", MessageCodes.IndiLost, SequenceEntityStatus.Failed, ("error", reason));
        _ = BroadcastStatusAsync();
        if (Interlocked.Exchange(ref _reconnecting, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                for (var delay = 2; ; delay = Math.Min(delay * 2, 30))
                {
                    await Task.Delay(TimeSpan.FromSeconds(delay));
                    if (_indi != null && !ReferenceEquals(_indi, client)) return; // someone reconnected meanwhile
                    try { await ConnectEquipmentAsync(); return; } catch { /* retry */ }
                }
            }
            finally { Interlocked.Exchange(ref _reconnecting, 0); }
        });
    }

    public async Task<LatestImage> PreviewAsync(double seconds, DeviceRole role, CancellationToken token)
    {
        if (IsRunning) throw Fail(MessageCodes.ErrorBusyPreview);
        var camera = _equipment.GetCamera(role) ?? throw Fail(MessageCodes.ErrorNoCamera, ("role", RoleLabel(role)));
        _activeExposure = T(MessageCodes.ActivityPreview, new Dictionary<string, object?> { ["seconds"] = Math.Round(seconds, 2), ["role"] = RoleLabel(role) });
        await BroadcastStatusAsync();
        try
        {
            var frame = await camera.ExposeAsync(new ExposureRequest(seconds), token);
            return await SetLatestAsync(frame, role, null);
        }
        finally
        {
            _activeExposure = null;
            await BroadcastStatusAsync();
        }
    }

    public async Task GotoAsync(double raHours, double decDegrees, CancellationToken token)
    {
        if (IsRunning) throw Fail(MessageCodes.ErrorBusyGoto);
        var mount = _equipment.Mount ?? throw Fail(MessageCodes.ErrorNoMount);
        Note("mount", MessageCodes.MountGoto, SequenceEntityStatus.Running, ("ra", Astro.FmtRa(raHours * 15)), ("dec", Astro.FmtDec(decDegrees)));
        await BroadcastStatusAsync();
        await mount.SlewAsync(new EquatorialCoordinates(raHours, decDegrees), token);
        Note("mount", MessageCodes.MountGotoDone, SequenceEntityStatus.Finished);
        await BroadcastStatusAsync();
    }

    // ------------------------------------------------------------------ plate solving + auto-goto

    public bool SolverAvailable => _solver.Available;
    public string SolverEngine => _solver.Engine;

    /// <summary>Takes a short frame on a camera and plate-solves it. Returns the solved J2000 position.</summary>
    public async Task<SolveResult> SolveAsync(double seconds, DeviceRole role, CancellationToken token)
    {
        if (IsRunning) throw Fail(MessageCodes.ErrorBusySolve);
        var camera = _equipment.GetCamera(role) ?? throw Fail(MessageCodes.ErrorNoCamera, ("role", RoleLabel(role)));
        _activeExposure = T(MessageCodes.ActivitySolve, new Dictionary<string, object?> { ["role"] = RoleLabel(role) });
        await BroadcastStatusAsync();
        try
        {
            var frame = await camera.ExposeAsync(new ExposureRequest(seconds), token);
            await SetLatestAsync(frame, role, null);
            var hint = await BuildHintAsync(token);
            Note("solve", MessageCodes.SolveRunning, SequenceEntityStatus.Running, ("engine", _solver.Engine));
            var result = await _solver.SolveAsync(frame.Data, frame.Format, hint, token);
            LastSolve = result;
            if (result.Success)
                Note("solve", MessageCodes.SolveSolved, SequenceEntityStatus.Finished,
                    ("ra", Astro.FmtRa(result.RaHours * 15)), ("dec", Astro.FmtDec(result.DecDegrees)),
                    ("scale", Math.Round(result.PixelScaleArcsec, 2)), ("seconds", Math.Round(result.ElapsedSeconds, 1)));
            else Note("solve", MessageCodes.SolveFailed, SequenceEntityStatus.Failed, ("error", result.Error));
            return result;
        }
        finally { _activeExposure = null; await BroadcastStatusAsync(); }
    }

    /// <summary>Auto-goto: slew to the J2000 target, then solve / sync / re-slew until centred (ASIAIR-style).</summary>
    public async Task<SolveResult> CenterOnAsync(double raHours, double decDegrees, double seconds, DeviceRole role,
        double toleranceArcmin, int maxIterations, CancellationToken token)
    {
        if (IsRunning) throw Fail(MessageCodes.ErrorBusy);
        var mount = _equipment.Mount ?? throw Fail(MessageCodes.ErrorNoMount);
        var camera = _equipment.GetCamera(role) ?? throw Fail(MessageCodes.ErrorNoCamera, ("role", RoleLabel(role)));
        if (!_solver.Available) throw Fail(MessageCodes.ErrorNoSolver);
        var target = new EquatorialCoordinates(raHours, decDegrees);
        _activeExposure = T(MessageCodes.ActivityAutoGoto);
        Note("autogoto", MessageCodes.AutoGotoTarget, SequenceEntityStatus.Running, ("ra", Astro.FmtRa(raHours * 15)), ("dec", Astro.FmtDec(decDegrees)));
        await BroadcastStatusAsync();
        try
        {
            await mount.SlewAsync(target, token);
            SolveResult last = SolveResult.Fail(_solver.Engine, "not solved");
            for (var i = 1; i <= maxIterations; i++)
            {
                var frame = await camera.ExposeAsync(new ExposureRequest(seconds), token);
                await SetLatestAsync(frame, role, null);
                last = await _solver.SolveAsync(frame.Data, frame.Format, await BuildHintAsync(token), token);
                LastSolve = last;
                if (!last.Success) throw Fail(MessageCodes.ErrorAutoGotoSolveFailed, ("error", last.Error));
                var errArcmin = SkyMath.SeparationArcmin(last.RaHours, last.DecDegrees, raHours, decDegrees);
                Note("autogoto", MessageCodes.AutoGotoIteration, SequenceEntityStatus.Running, ("i", i), ("arcmin", Math.Round(errArcmin, 1)));
                await BroadcastStatusAsync();
                if (errArcmin <= toleranceArcmin)
                {
                    Note("autogoto", MessageCodes.AutoGotoCentered, SequenceEntityStatus.Finished, ("arcmin", Math.Round(errArcmin, 1)), ("i", i));
                    return last;
                }
                await mount.SyncAsync(new EquatorialCoordinates(last.RaHours, last.DecDegrees), token);
                await mount.SlewAsync(target, token);
            }
            Note("autogoto", MessageCodes.AutoGotoNotReached, SequenceEntityStatus.Failed);
            return last;
        }
        finally { _activeExposure = null; await BroadcastStatusAsync(); }
    }

    /// <summary>Solver hint from the mount's current pointing and the main camera pixel scale, when known.</summary>
    private async Task<SolveHint> BuildHintAsync(CancellationToken token)
    {
        double? ra = null, dec = null;
        try { if (_equipment.Mount is { IsConnected: true } m) { var p = await m.GetCoordinatesAsync(token); ra = p.RaHours; dec = p.DecDegrees; } }
        catch { /* hint is optional */ }
        return new SolveHint(ra, dec, null, null);
    }

    public async Task DeviceCommandAsync(string command, JsonElement args, CancellationToken token)
    {
        if (IsRunning) throw Fail(MessageCodes.ErrorBusy);
        switch (command)
        {
            case "park": await (_equipment.Mount ?? throw Fail(MessageCodes.ErrorNoMount)).ParkAsync(token); break;
            case "filter":
                var wheel = _equipment.FilterWheel ?? throw Fail(MessageCodes.ErrorNoFilterWheel);
                await wheel.SelectAsync(args.GetProperty("slot").GetInt32(), token); break;
            case "focus":
                var f = _equipment.Focuser ?? throw Fail(MessageCodes.ErrorNoFocuser);
                await f.MoveToAsync(args.GetProperty("position").GetInt32(), token); break;
            case "cool":
                var cam = _equipment.GetCamera(DeviceRole.Main) ?? throw Fail(MessageCodes.ErrorNoCamera, ("role", RoleLabel(DeviceRole.Main)));
                await cam.SetCoolingAsync(args.TryGetProperty("target", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : null, token); break;
            case "panel":
                var p = _equipment.FlatPanel ?? throw Fail(MessageCodes.ErrorNoFlatPanel);
                if (args.TryGetProperty("cover", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False) await p.SetCoverAsync(c.GetBoolean(), token);
                if (args.TryGetProperty("light", out var l)) await p.SetLightAsync(l.GetBoolean(), args.TryGetProperty("brightness", out var b) && b.ValueKind == JsonValueKind.Number ? b.GetInt32() : null, token);
                break;
            case "guide_start":
                await (_equipment.Guider ?? throw Fail(MessageCodes.ErrorNoGuider)).StartGuidingAsync(
                    new SettleSettings(), args.TryGetProperty("recalibrate", out var rc) && rc.ValueKind == JsonValueKind.True, token); break;
            case "guide_stop":
                await (_equipment.Guider ?? throw Fail(MessageCodes.ErrorNoGuider)).StopGuidingAsync(token); break;
            case "guide_dither":
                await (_equipment.Guider ?? throw Fail(MessageCodes.ErrorNoGuider)).DitherAsync(
                    args.TryGetProperty("pixels", out var dp) && dp.ValueKind == JsonValueKind.Number ? dp.GetDouble() : 3, false, new SettleSettings(), token); break;
            default: throw Fail(MessageCodes.ErrorUnknownCommand, ("command", command));
        }
        await BroadcastStatusAsync();
    }

    // ------------------------------------------------------------------ plans

    public void SavePlans(PlanBook book)
    {
        Plans = book;
        _planStore.Save(book);
        _ = BroadcastStatusAsync();
    }

    public SequentialContainer CompilePlan(Plan plan) => PlanCompiler.Compile(plan, Observer, DateTimeOffset.Now);

    public void ActivatePlan(string id)
    {
        if (IsRunning) throw Fail(MessageCodes.ErrorBusy);
        var plan = Plans.Plans.FirstOrDefault(p => p.Id == id) ?? throw Fail(MessageCodes.ErrorPlanNotFound);
        if (!plan.Targets.Any(t => t.Enabled)) throw Fail(MessageCodes.ErrorPlanNoTarget);
        Sequence = CompilePlan(plan);
        File.WriteAllText(SequencePath, Serializer.Serialize(Sequence));
        Plans.ActiveId = id;
        _planStore.Save(Plans);
        _lastResult = null;
        Note("plan", MessageCodes.PlanLoaded, SequenceEntityStatus.Running, ("name", plan.Name), ("count", plan.Targets.Count(t => t.Enabled)));
        _ = BroadcastStatusAsync();
    }

    // ------------------------------------------------------------------ sequence

    private string SequencePath => Path.Combine(_options.DataFolder, "current.sequence.json");

    public void ReplaceSequence(string json)
    {
        if (IsRunning) throw Fail(MessageCodes.ErrorSequenceLocked);
        Sequence = Serializer.Deserialize(json);
        File.WriteAllText(SequencePath, json);
        Plans.ActiveId = null;
        _lastResult = null;
        _ = BroadcastStatusAsync();
    }

    public void LoadSample()
    {
        if (IsRunning) throw Fail(MessageCodes.ErrorBusy);
        Sequence = Sample();
        File.WriteAllText(SequencePath, Serializer.Serialize(Sequence));
        Plans.ActiveId = null;
        _lastResult = null;
        _ = BroadcastStatusAsync();
    }

    public void Start()
    {
        if (IsRunning) throw Fail(MessageCodes.ErrorAlreadyRunning);
        _runCts = new CancellationTokenSource();
        var services = new SimpleServiceProvider()
            .Add<IEquipmentRegistry>(_equipment)
            .Add<IObserverProvider>(new StaticObserver(Observer))
            .Add<IPlateSolver>(_solver)
            .Add<IImageStore>(new PreviewingImageStore(new FileImageStore(CapturesPath), this));
        var context = new SequenceContext(services, _hub);
        var token = _runCts.Token;
        _lastResult = null;
        _runTask = Task.Run(async () =>
        {
            try
            {
                _lastResult = await new Sequencer.Execution.Sequencer().RunAsync(Sequence, context, token);
                NoteResult(_lastResult);
            }
            catch (Exception ex)
            {
                _lastResult = new SequenceRunResult(SequenceOutcome.Aborted, Array.Empty<string>(), ex);
                Note("sequence", MessageCodes.SequenceUnexpected, SequenceEntityStatus.Failed, ("error", ex.Message));
            }
            await BroadcastStatusAsync();
        });
        _ = BroadcastStatusAsync();
    }

    public void Stop() => _runCts?.Cancel();

    private string CapturesPath => Path.IsPathRooted(_options.CapturesFolder) ? _options.CapturesFolder : Path.Combine(_options.DataFolder, _options.CapturesFolder);

    private void NoteResult(SequenceRunResult r)
    {
        switch (r.Outcome)
        {
            case SequenceOutcome.Completed: Note("sequence", MessageCodes.SequenceCompleted, SequenceEntityStatus.Finished); break;
            case SequenceOutcome.Cancelled: Note("sequence", MessageCodes.SequenceCancelled, SequenceEntityStatus.Failed); break;
            case SequenceOutcome.Aborted: Note("sequence", MessageCodes.SequenceAborted, SequenceEntityStatus.Failed, ("error", r.Error?.Message ?? "")); break;
            default: Note("sequence", MessageCodes.SequenceInvalid, SequenceEntityStatus.Failed, ("problems", string.Join(" ; ", r.Problems))); break;
        }
    }

    // ------------------------------------------------------------------ images

    internal async Task<LatestImage> SetLatestAsync(ImageFrame frame, DeviceRole role, string? savedPath, ImageMetadata? meta = null)
    {
        var (png, stats, thumb, stars) = await Task.Run(() =>
        {
            var (full, st) = FitsPreview.ToPng(frame.Data);
            var (small, _) = FitsPreview.ToPng(frame.Data, 320);
            StarStats measured;
            try { var (w, h, px) = FitsPreview.Read(frame.Data); measured = StarMeasure.Measure(px, w, h); }
            catch (Exception ex) { _log.LogDebug(ex, "Star measure failed"); measured = StarMeasure.None; }
            return (full, st, small, measured);
        });
        var image = new LatestImage(Interlocked.Increment(ref _imageCounter), png, frame.DeviceName, role.ToString(), frame.ExposureSeconds, frame.StartedUtc, stats, savedPath);
        Latest = image;

        var preview = savedPath is null;
        var filter = meta?.Filter;
        var imageType = meta?.ImageType ?? "Preview";
        if (filter is not null && imageType.EndsWith("_" + filter, StringComparison.Ordinal)) imageType = imageType[..^(filter.Length + 1)];
        CaptureEntry? entry = null;
        try
        {
            entry = Captures.Add(new CaptureEntry(0, frame.StartedUtc, meta?.Target ?? "", role.ToString(), filter, imageType,
                frame.ExposureSeconds, meta?.Gain, savedPath, Math.Round(stats.Median, 1),
                stars.MedianHfr is { } hfr ? Math.Round(hfr, 2) : null, stars.StarCount, preview), thumb, preview ? png : null);
        }
        catch (IOException ex) { _log.LogWarning(ex, "Capture index write failed"); }

        await BroadcastAsync(new { type = "image", image = ImageDto(image), entry });
        return image;
    }

    private static object ImageDto(LatestImage i) => new
    {
        i.Id, i.Device, i.Role, i.ExposureSeconds, i.Time, i.SavedPath,
        width = i.Stats.Width, height = i.Stats.Height, median = Math.Round(i.Stats.Median), max = Math.Round(i.Stats.Max),
        url = $"/api/image/latest.png?id={i.Id}",
    };

    // ------------------------------------------------------------------ status + realtime

    public object Status()
    {
        var now = DateTimeOffset.Now;
        var noon = new DateTimeOffset(now.Date.AddHours(now.Hour < 12 ? -12 : 12), now.Offset);
        var night = Astro.Night(Observer, noon);
        return new
        {
            type = "status",
            server = new { time = now, mode = Profile.Mode, simulated = Profile.Mode == "sim", indi = Profile.Mode == "sim" ? null : $"{Profile.IndiHost}:{Profile.IndiPort}", managedIndi = ManagesIndi, clients = _clients.Count },
            observer = Profile.Observer,
            night = new { sunset = night.Sunset?.ToLocalTime(), dusk = night.AstroDusk?.ToLocalTime(), dawn = night.AstroDawn?.ToLocalTime(), sunrise = night.Sunrise?.ToLocalTime() },
            equipment = new { error = _equipmentError, activeExposure = _activeExposure, roles = Roles() },
            solver = new
            {
                available = _solver.Available, engine = _solver.Engine,
                last = LastSolve is { } ls ? new { ls.Success, ls.RaHours, ls.DecDegrees, ls.RotationDeg, ls.PixelScaleArcsec, ls.FovWidthDeg, ls.FovHeightDeg, ls.Engine, ls.ElapsedSeconds, ls.Error } : null,
            },
            sequence = new
            {
                running = IsRunning,
                outcome = _lastResult?.Outcome.ToString(),
                problems = _lastResult?.Problems,
                error = _lastResult?.Error?.Message,
                estimatedSeconds = Sequence.GetEstimatedDuration().TotalSeconds,
                progress = SequenceProgress.Compute(Sequence, IsRunning, now),
                activePlanId = Plans.ActiveId,
                tree = Node(Sequence),
            },
            image = Latest is null ? null : ImageDto(Latest),
        };
    }

    private IEnumerable<object> Roles()
    {
        foreach (var role in Enum.GetValues<DeviceRole>())
        {
            var cfg = Profile.Roles.GetValueOrDefault(role);
            _roleStates.TryGetValue(role, out var state);
            IDevice? device = role switch
            {
                DeviceRole.Mount => _equipment.Mount, DeviceRole.Focuser => _equipment.Focuser,
                DeviceRole.FilterWheel => _equipment.FilterWheel, DeviceRole.FlatPanel => _equipment.FlatPanel,
                DeviceRole.Guider => _equipment.Guider,
                _ => _equipment.GetCamera(role),
            };
            if (cfg == null && device == null && state == null) { yield return new { role = role.ToString(), label = RoleLabels[role], configured = false }; continue; }
            object? details = null;
            try
            {
                details = device switch
                {
                    ICamera c => new { temperature = c.Temperature, canCool = c.CanCool },
                    IMount m when m.IsConnected => Mount(m),
                    IFocuser f => new { position = f.Position, temperature = f.Temperature },
                    IFilterWheel w => new { filters = w.FilterNames, slot = w.CurrentSlot },
                    IFlatPanel p => new { light = p.LightOn, brightness = p.Brightness, hasCover = p.HasCover, coverOpen = p.CoverOpen },
                    IGuider g => new { state = g.State.ToString(), rms = g.Stats?.TotalRms, arcsec = g.Stats?.TotalArcsec, steps = g.Stats?.Steps },
                    _ => null,
                };
            }
            catch { /* a device mid-reconnect must not break the status */ }
            yield return new
            {
                role = role.ToString(), label = RoleLabels[role], configured = true,
                driver = cfg?.Driver ?? state?.Driver, wanted = cfg?.Device, device = device?.Name ?? state?.Device,
                connected = device?.IsConnected == true, error = state?.Error, details,
            };
        }
    }

    private object Mount(IMount m)
    {
        var pos = m.GetCoordinatesAsync().GetAwaiter().GetResult();
        var (ra, dec) = Astro.PrecessFromJ2000(pos.RaHours * 15, pos.DecDegrees, DateTimeOffset.UtcNow);
        var h = Astro.ToHorizontal(ra, dec, Observer, DateTimeOffset.UtcNow);
        return new { raHours = pos.RaHours, decDegrees = pos.DecDegrees, altitude = h.AltitudeDeg, azimuth = h.AzimuthDeg, parked = m.IsParked };
    }

    private object Node(ISequenceEntity e)
    {
        var c = e as ISequenceContainer;
        var typeName = SafeName(e);
        var descriptor = Registry.Catalog().FirstOrDefault(d => d.TypeName == typeName);
        return new
        {
            id = e.Id,
            type = descriptor?.DisplayName ?? e.GetType().Name,
            typeName,
            name = e.Name,
            status = e.Status.ToString(),
            summary = Summary(e),
            @params = Params(e, descriptor),
            estimatedSeconds = (e as ISequenceItem)?.GetEstimatedDuration().TotalSeconds,
            conditions = c?.Conditions.Select(Node).ToList(),
            triggers = c?.Triggers.Select(Node).ToList(),
            items = c?.Items.Select(Node).ToList(),
        };
    }

    /// <summary>Valeurs des paramètres d'une entité (noms du catalogue), pour que le client compose le résumé dans sa langue.</summary>
    private static Dictionary<string, object?> Params(ISequenceEntity e, EntityDescriptor? descriptor)
    {
        var values = new Dictionary<string, object?>();
        if (descriptor is null) return values;
        foreach (var p in descriptor.Parameters)
        {
            if (p.Name is "name") continue;
            var prop = e.GetType().GetProperty(p.Name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.IgnoreCase);
            if (prop is null) continue;
            var v = prop.GetValue(e);
            values[p.Name] = v is Enum ? v.ToString() : v;
        }
        return values;
    }

    private string SafeName(ISequenceEntity e) { try { return Registry.NameOf(e.GetType()); } catch { return e.GetType().Name; } }

    private static string Summary(ISequenceEntity e) => e switch
    {
        TakeExposure t => $"{RoleLabels[t.Role]} · {t.Count} × {t.ExposureSeconds:0.##} s{(string.IsNullOrWhiteSpace(t.Filter) ? "" : " · " + t.Filter)} · {t.ImageType}",
        SlewToTarget s => s.InheritFromTarget ? "vers la cible" : $"AD {s.RaHours:0.000} h, Déc {s.DecDegrees:+0.00;-0.00}°",
        WaitForTimeSpan w => $"{w.Seconds:0.##} s",
        WaitUntilTime w => w.Time,
        WaitForAltitude w => $"{w.MinAltitude:0}°",
        SwitchFilter f => f.Filter,
        CoolCamera c => $"{c.TargetCelsius:0} °C",
        LoopCondition l => $"{Math.Min(l.CompletedIterations + 1, l.Iterations)} / {l.Iterations}",
        TimeSpanCondition t => $"pendant {t.DurationSeconds / 60:0} min",
        UntilTimeCondition u => $"jusqu'à {u.Until}",
        StopAtTimeCondition u => $"à {u.Until}",
        AltitudeAboveCondition a => $"{a.MinAltitude:0}°",
        TargetContainer t => $"AD {t.RaHours:0.000} h, Déc {t.DecDegrees:+0.00;-0.00}°",
        _ => "",
    };

    public IReadOnlyList<SequenceEvent> JournalEntries() { lock (_journal) return _journal.TakeLast(300).ToList(); }

    private void OnEvent(SequenceEvent e)
    {
        Journal(e);
        _ = BroadcastStatusAsync();
    }

    private void Journal(SequenceEvent e)
    {
        // Messages à code : texte de repli dans la langue du profil (le client retraduit avec code + args).
        if (e.Code is { } code && T(code, e.Args) is var text && text != code) e = e with { Message = text };
        lock (_journal) { _journal.Add(e); if (_journal.Count > 2000) _journal.RemoveRange(0, 500); }
        _ = BroadcastAsync(new { type = "event", @event = EventDto(e) });
    }

    private static object EventDto(SequenceEvent e) =>
        new { e.Time, e.EntityName, e.EntityType, status = e.Status.ToString(), e.Message, e.Code, e.Args };

    // ------------------------------------------------------------------ messages traduisibles

    private static Dictionary<string, object?>? ToArgs((string Key, object? Value)[] args) =>
        args.Length == 0 ? null : args.ToDictionary(a => a.Key, a => a.Value);

    /// <summary>Texte d'un code dans la langue du profil.</summary>
    private string T(string code, IReadOnlyDictionary<string, object?>? args = null) => _texts.Format(Profile.Language, code, args);

    private string RoleLabel(DeviceRole role) => T("role." + role);

    /// <summary>Erreur pour l'utilisateur : code + arguments, message traduit en repli.</summary>
    private UserException Fail(string code, params (string Key, object? Value)[] args)
    {
        var a = ToArgs(args);
        return new UserException(code, a, T(code, a));
    }

    /// <summary>Entrée de journal du serveur. <paramref name="source"/> est une clé courte (traduite par le client via <c>source.*</c>).</summary>
    private void Note(string source, string code, SequenceEntityStatus status = SequenceEntityStatus.Running, params (string Key, object? Value)[] args)
    {
        var a = ToArgs(args);
        Journal(new SequenceEvent(DateTimeOffset.UtcNow, Guid.Empty, "Server", source, status, T(code, a), code, a));
    }

    public async Task HandleClientAsync(WebSocket socket, CancellationToken token)
    {
        var gate = new SemaphoreSlim(1, 1);
        _clients[socket] = gate;
        try
        {
            await SendAsync(socket, gate, Status());
            await SendAsync(socket, gate, new { type = "journal", entries = JournalEntries().Select(EventDto) });
            _ = BroadcastStatusAsync();
            var buffer = new byte[1024];
            while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
            {
                var r = await socket.ReceiveAsync(buffer, token);
                if (r.MessageType == WebSocketMessageType.Close) break;
            }
        }
        catch (Exception) { /* client went away */ }
        finally
        {
            _clients.TryRemove(socket, out _);
            _ = BroadcastStatusAsync();
        }
    }

    private int _statusPending;
    public async Task BroadcastStatusAsync()
    {
        if (Interlocked.Exchange(ref _statusPending, 1) == 1) return;
        await Task.Delay(50);
        Interlocked.Exchange(ref _statusPending, 0);
        object status;
        try { status = Status(); }
        catch (Exception ex) { _log.LogWarning(ex, "Status failed"); return; }
        await BroadcastAsync(status);
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    private async Task BroadcastAsync(object message)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        foreach (var (socket, gate) in _clients)
        {
            try { await SendRawAsync(socket, gate, bytes); }
            catch { _clients.TryRemove(socket, out _); }
        }
    }

    private static Task SendAsync(WebSocket socket, SemaphoreSlim gate, object message) =>
        SendRawAsync(socket, gate, JsonSerializer.SerializeToUtf8Bytes(message, Json));

    private static async Task SendRawAsync(WebSocket socket, SemaphoreSlim gate, byte[] bytes)
    {
        await gate.WaitAsync();
        try { if (socket.State == WebSocketState.Open) await socket.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { gate.Release(); }
    }

    // ------------------------------------------------------------------ helpers

    private SequenceContainer LoadOrSample()
    {
        try
        {
            if (File.Exists(SequencePath)) return Serializer.Deserialize(File.ReadAllText(SequencePath));
        }
        catch (Exception ex) { _log.LogWarning(ex, "Could not load {File}, using the sample", SequencePath); }
        return Sample();
    }

    public static SequentialContainer Sample()
    {
        var root = new SequentialContainer { Name = "Nuit d'essai" };
        var target = new TargetContainer { Name = "M42 · Orion", TargetName = "M42", RaHours = 5.5881, DecDegrees = -5.3911 };
        target.Add(new SlewToTarget { Name = "GoTo M42", Attempts = 2, ErrorBehavior = ErrorBehavior.SkipContainerOnError });
        var loop = new SequentialContainer { Name = "Boucle d'acquisition" };
        loop.Add(new LoopCondition { Iterations = 3 });
        loop.Add(new TakeExposure { Name = "Poses L 5 s", ExposureSeconds = 5, Count = 4 });
        loop.Add(new WaitForTimeSpan { Name = "Stabilisation", Seconds = 2 });
        target.Add(loop);
        root.Add(target);
        return root;
    }

    public async ValueTask DisposeAsync()
    {
        _runCts?.Cancel();
        if (_indi != null) await _indi.DisposeAsync();
        await _indiServer.DisposeAsync();
    }

    /// <summary>Saves frames to disk and publishes a stretched preview to every client.</summary>
    private sealed class PreviewingImageStore(IImageStore inner, Session session) : IImageStore
    {
        public async Task<string> SaveAsync(ImageFrame frame, ImageMetadata metadata, CancellationToken token = default)
        {
            var path = await inner.SaveAsync(frame, metadata, token);
            try { await session.SetLatestAsync(frame, metadata.Role, path, metadata); }
            catch (Exception ex) { session._log.LogWarning(ex, "Preview failed for {Path}", path); }
            return path;
        }
    }
}
