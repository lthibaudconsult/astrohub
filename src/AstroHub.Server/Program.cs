// Licensed under the Mozilla Public License 2.0.
using System.Text.Json;
using AstroHub.Equipment;
using AstroHub.Server;

var builder = WebApplication.CreateBuilder(args);
var options = builder.Configuration.GetSection("AstroHub").Get<HubOptions>() ?? new HubOptions();
if (args.Contains("--sim")) options.Simulated = true;
builder.WebHost.UseUrls(options.Urls);
builder.Services.AddSingleton(options);
builder.Services.AddSingleton(sp => new ServerTexts(Path.Combine(sp.GetRequiredService<IWebHostEnvironment>().WebRootPath, "i18n")));
builder.Services.AddSingleton<Session>();
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.MimeTypes = Microsoft.AspNetCore.ResponseCompression.ResponseCompressionDefaults.MimeTypes.Concat(new[] { "application/json" });
});
builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
    o.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString;
});

var app = builder.Build();
var session = app.Services.GetRequiredService<Session>();
app.UseResponseCompression();
app.UseDefaultFiles();
app.UseStaticFiles(new StaticFileOptions
{
    // Catalog files are big and immutable per release; everything else must refresh on reload.
    OnPrepareResponse = ctx => ctx.Context.Response.Headers.CacheControl =
        ctx.File.Name.EndsWith(".json") ? "public, max-age=86400" : "no-cache",
});
app.UseWebSockets();

app.Map("/ws", async (HttpContext http) =>
{
    if (!http.WebSockets.IsWebSocketRequest) { http.Response.StatusCode = 400; return; }
    using var socket = await http.WebSockets.AcceptWebSocketAsync();
    await session.HandleClientAsync(socket, http.RequestAborted);
});

var api = app.MapGroup("/api");
api.MapGet("/status", () => Results.Json(session.Status()));
api.MapGet("/catalog", () => Results.Json(session.Registry.Catalog(), AstroHub.Sequencer.Serialization.SequenceSerializer.Options));
api.MapGet("/journal", () => Results.Json(session.JournalEntries()));

// ---- profile & equipment
api.MapGet("/profile", () => Results.Json(session.Profile, JsonStore<Profile>.Options));
api.MapPut("/profile", async (HttpRequest req, bool? reconnect) =>
{
    var profile = await JsonSerializer.DeserializeAsync<Profile>(req.Body, JsonStore<Profile>.Options);
    if (profile is null) return ApiErrors.EmptyBody();
    return await TryAsync(() => session.UpdateProfileAsync(profile, reconnect ?? false));
});
api.MapPut("/profile/language", (LanguageRequest r) => TryAsync(() => session.SetLanguageAsync(r.Language ?? "")));
api.MapGet("/indi/drivers", () => Results.Json(session.Drivers().Select(d => new { d.Executable, d.Label, d.Manufacturer, d.Group, d.Version, d.Installed, roles = d.Roles.Select(r => r.ToString()) })));
api.MapGet("/indi/devices", () => Results.Json(session.IndiDevices()));
api.MapPost("/equipment/connect", () => TryAsync(() => session.ConnectEquipmentAsync()));
api.MapPost("/device/{command}", async (string command, HttpRequest req, CancellationToken token) =>
{
    using var doc = await JsonDocument.ParseAsync(req.Body, cancellationToken: token);
    return await TryAsync(() => session.DeviceCommandAsync(command, doc.RootElement.Clone(), token));
});
api.MapPost("/camera/preview", async (PreviewRequest r, CancellationToken token) =>
{
    try { var img = await session.PreviewAsync(r.Seconds, r.Role ?? DeviceRole.Main, token); return Results.Ok(new { img.Id }); }
    catch (Exception ex) { return ApiErrors.From(ex); }
});
api.MapPost("/mount/goto", (GotoRequest r, CancellationToken token) => TryAsync(() => session.GotoAsync(r.RaHours, r.DecDegrees, token)));
api.MapPost("/solve", async (SolveRequest r, CancellationToken token) =>
{
    try { return Results.Json(await session.SolveAsync(r.Seconds ?? 3, r.Role ?? DeviceRole.Main, token)); }
    catch (Exception ex) { return ApiErrors.From(ex); }
});
api.MapPost("/mount/center", async (CenterRequest r, CancellationToken token) =>
{
    try { return Results.Json(await session.CenterOnAsync(r.RaHours, r.DecDegrees, r.Seconds ?? 3, r.Role ?? DeviceRole.Main, r.ToleranceArcmin ?? 1.0, r.MaxIterations ?? 5, token)); }
    catch (Exception ex) { return ApiErrors.From(ex); }
});
api.MapGet("/image/latest.png", () => session.Latest is { } img ? Results.File(img.Png, "image/png") : Results.NotFound());

// ---- dashboard layout
api.MapGet("/layout", () => Results.Json(session.Layout, JsonStore<LayoutBook>.Options));
api.MapPut("/layout", async (HttpRequest req) =>
{
    LayoutBook? book;
    try { book = await JsonSerializer.DeserializeAsync<LayoutBook>(req.Body, JsonStore<LayoutBook>.Options); }
    catch (JsonException ex) { return ApiErrors.From(ex); }
    if (book is null) return ApiErrors.EmptyBody();
    return Results.Json(await session.SaveLayoutAsync(book), JsonStore<LayoutBook>.Options);
});

// ---- capture history
api.MapGet("/images", (int? limit, long? before) => Results.Json(session.Captures.List(limit ?? 50, before)));
api.MapGet("/images/{id:long}/thumb.png", (long id) =>
    session.Captures.Thumb(id) is { } png ? Results.File(png, "image/png") : Results.NotFound());
api.MapGet("/images/{id:long}/preview.png", async (long id, HttpResponse res) =>
{
    // Régénérée depuis le FITS à chaque demande : le fichier peut avoir été déplacé ou supprimé depuis.
    res.Headers.CacheControl = "no-store";
    return await Task.Run(() => session.Captures.PreviewPng(id)) is { } png ? Results.File(png, "image/png") : Results.NotFound();
});

// ---- plans (ASIAIR-style)
api.MapGet("/plans", () => Results.Json(session.Plans, JsonStore<PlanBook>.Options));
api.MapPut("/plans", async (HttpRequest req) =>
{
    var book = await JsonSerializer.DeserializeAsync<PlanBook>(req.Body, JsonStore<PlanBook>.Options);
    if (book is null) return ApiErrors.EmptyBody();
    return Try(() => session.SavePlans(book));
});
api.MapPost("/plans/compile", async (HttpRequest req) =>
{
    var plan = await JsonSerializer.DeserializeAsync<Plan>(req.Body, JsonStore<Plan>.Options);
    if (plan is null) return ApiErrors.EmptyBody();
    var seq = session.CompilePlan(plan);
    return Results.Json(new { estimatedSeconds = seq.GetEstimatedDuration().TotalSeconds, sequence = JsonDocument.Parse(session.Serializer.Serialize(seq)).RootElement });
});
api.MapPost("/plans/{id}/activate", (string id) => Try(() => session.ActivatePlan(id)));

// ---- advanced sequence (blocks)
api.MapGet("/sequence", () => Results.Text(session.Serializer.Serialize(session.Sequence), "application/json"));
api.MapPut("/sequence", async (HttpRequest req) =>
{
    using var reader = new StreamReader(req.Body);
    var json = await reader.ReadToEndAsync();
    return Try(() => session.ReplaceSequence(json));
});
api.MapPost("/sequence/sample", () => Try(session.LoadSample));
api.MapPost("/sequence/start", () => Try(session.Start));
api.MapPost("/sequence/stop", () => { session.Stop(); return Results.Ok(); });

// Connect the equipment at startup, without blocking the web server if INDI is not up yet.
_ = Task.Run(async () =>
{
    try { await session.ConnectEquipmentAsync(); }
    catch (Exception ex) { app.Logger.LogWarning("Équipement non connecté au démarrage : {Message}", ex.Message); }
});
// Periodic push so clients see the mount move during a slew and temperatures change.
_ = Task.Run(async () =>
{
    while (true)
    {
        await Task.Delay(2000);
        try { await session.BroadcastStatusAsync(); } catch { }
    }
});

app.Lifetime.ApplicationStopping.Register(() => session.DisposeAsync().AsTask().Wait(3000));
app.Logger.LogInformation("AstroHub écoute sur {Urls} (mode {Mode})", options.Urls, session.Profile.Mode);
app.Run();

static IResult Try(Action action)
{
    try { action(); return Results.Ok(); }
    catch (Exception ex) { return ApiErrors.From(ex); }
}

static async Task<IResult> TryAsync(Func<Task> action)
{
    try { await action(); return Results.Ok(); }
    catch (Exception ex) { return ApiErrors.From(ex); }
}

record PreviewRequest(double Seconds, DeviceRole? Role);
record LanguageRequest(string? Language);
record GotoRequest(double RaHours, double DecDegrees);
record SolveRequest(double? Seconds, DeviceRole? Role);
record CenterRequest(double RaHours, double DecDegrees, double? Seconds, DeviceRole? Role, double? ToleranceArcmin, int? MaxIterations);
