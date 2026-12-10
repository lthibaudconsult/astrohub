// Licensed under the Mozilla Public License 2.0.
using System.Reflection;
using System.Text.Json;
using AstroHub.Equipment;
using AstroHub.Equipment.Simulation;
using AstroHub.Sequencer.Containers;
using AstroHub.Sequencer.Execution;
using AstroHub.Sequencer.Items;
using AstroHub.Sequencer.Serialization;
using AstroHub.Server;
using Microsoft.Extensions.Logging.Abstractions;

namespace AstroHub.Tests;

public class MessageCodeTests
{
    internal static string I18nFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "AstroHub.sln")))
                return Path.Combine(dir.FullName, "src", "AstroHub.Server", "wwwroot", "i18n");
        throw new DirectoryNotFoundException("AstroHub.sln introuvable");
    }

    private static Dictionary<string, string> Dict(string lang) =>
        JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(I18nFolder(), lang + ".json")))!;

    private static IEnumerable<string> Codes() =>
        typeof(MessageCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string)).Select(f => (string)f.GetRawConstantValue()!);

    private static SequenceEntityRegistry Registry() =>
        SequenceEntityRegistry.CreateDefault().RegisterAssembly(typeof(TakeExposure).Assembly);

    [Fact]
    public void Fr_and_en_have_exactly_the_same_keys()
    {
        var fr = Dict("fr").Keys.ToHashSet();
        var en = Dict("en").Keys.ToHashSet();
        Assert.Empty(fr.Except(en));
        Assert.Empty(en.Except(fr));
    }

    [Fact]
    public void No_translation_is_empty()
    {
        foreach (var lang in new[] { "fr", "en" })
            Assert.Empty(Dict(lang).Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => $"{lang}:{kv.Key}"));
    }

    [Fact]
    public void Every_message_code_exists_in_both_dictionaries()
    {
        var codes = Codes().ToList();
        Assert.NotEmpty(codes);
        foreach (var lang in new[] { "fr", "en" })
            Assert.Empty(codes.Except(Dict(lang).Keys).Select(c => $"{lang}:{c}"));
    }

    [Fact]
    public void Every_registered_entity_has_a_name_in_both_dictionaries()
    {
        var keys = Registry().Catalog().Select(d => $"entity.{d.TypeName}.name").ToList();
        foreach (var lang in new[] { "fr", "en" })
            Assert.Empty(keys.Except(Dict(lang).Keys).Select(k => $"{lang}:{k}"));
    }

    [Fact]
    public void Every_entity_parameter_has_a_label()
    {
        var fr = Dict("fr");
        var missing = Registry().Catalog()
            .SelectMany(d => d.Parameters.Select(p => (d.TypeName, p.Name)))
            .Where(x => !fr.ContainsKey($"entity.{x.TypeName}.param.{x.Name}") && !fr.ContainsKey($"param.{x.Name}"))
            .Select(x => $"{x.TypeName}.{x.Name}");
        Assert.Empty(missing);
    }

    [Fact]
    public void Roles_and_statuses_have_labels()
    {
        var fr = Dict("fr");
        Assert.Empty(Enum.GetNames<DeviceRole>().Select(r => "role." + r).Except(fr.Keys));
        Assert.Empty(Enum.GetNames<AstroHub.Sequencer.Entities.SequenceEntityStatus>().Select(s => "status." + s).Except(fr.Keys));
    }

    [Fact]
    public void Format_fills_placeholders()
    {
        var texts = new ServerTexts(I18nFolder());
        var s = texts.Format("en", MessageCodes.AutoGotoIteration, new Dictionary<string, object?> { ["i"] = 2, ["arcmin"] = 0.4 });
        Assert.Contains("2", s);
        Assert.Contains("0.4", s);
        Assert.DoesNotContain("{", s);
    }

    [Fact]
    public void Format_uses_the_language_number_format()
    {
        var texts = new ServerTexts(I18nFolder());
        var s = texts.Format("fr", MessageCodes.AutoGotoIteration, new Dictionary<string, object?> { ["i"] = 2, ["arcmin"] = 0.4 });
        Assert.Contains("0,4", s);
    }

    [Fact]
    public void Format_unknown_code_returns_the_code()
    {
        var texts = new ServerTexts(I18nFolder());
        Assert.Equal("msg.does.not.exist", texts.Format("en", "msg.does.not.exist", null));
    }

    [Fact]
    public void Format_missing_argument_keeps_the_placeholder()
    {
        var texts = new ServerTexts(I18nFolder());
        var s = texts.Format("en", MessageCodes.AutoGotoIteration, new Dictionary<string, object?> { ["i"] = 3 });
        Assert.Contains("3", s);
        Assert.Contains("{arcmin}", s);
    }

    [Fact]
    public void Unknown_language_falls_back_to_french()
    {
        var texts = new ServerTexts(I18nFolder());
        Assert.Equal(texts.Format("fr", MessageCodes.SequenceCompleted, null), texts.Format("de", MessageCodes.SequenceCompleted, null));
    }

    [Fact]
    public async Task Take_exposure_reports_coded_progress()
    {
        var camera = new SimulatedCamera("main") { TimeScale = 0.0001 };
        await camera.ConnectAsync();
        var services = new SimpleServiceProvider()
            .Add<IEquipmentRegistry>(new EquipmentRegistry().SetCamera(DeviceRole.Main, camera))
            .Add<IImageStore>(new MemoryImageStore());
        var hub = new SequenceEventHub();
        var events = new List<SequenceEvent>();
        hub.Published += e => { lock (events) events.Add(e); };
        var root = new SequentialContainer();
        root.Add(new TakeExposure { ExposureSeconds = 1, Count = 2 });

        await new Sequencer.Execution.Sequencer().RunAsync(root, Ctx.Create(services, hub));

        var exposing = events.Where(e => e.Code == MessageCodes.ItemExposing).ToList();
        Assert.Equal(2, exposing.Count);
        Assert.Equal(2, exposing[1].Args!["i"]);
        Assert.Equal(2, exposing[1].Args!["count"]);
    }

    [Fact]
    public async Task Changing_the_language_saves_only_the_language()
    {
        var data = Path.Combine(Path.GetTempPath(), "astrohub-session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(data);
        var file = Path.Combine(data, "profile.json");
        File.WriteAllText(file, "{\"mode\":\"indi\",\"indiHost\":\"192.168.1.50\",\"language\":\"fr\"}");
        var session = new Session(new HubOptions { DataFolder = data, Simulated = true }, NullLogger<Session>.Instance, new ServerTexts(I18nFolder()));
        try
        {
            Assert.Equal("sim", session.Profile.Mode); // forcé en mémoire par --sim
            await session.SetLanguageAsync("en");
            var saved = new JsonStore<Profile>(file, () => new Profile()).Load();
            Assert.Equal("en", saved.Language);
            Assert.Equal("indi", saved.Mode);
            Assert.Equal("192.168.1.50", saved.IndiHost);
            Assert.Equal("en", session.Profile.Language);
            await Assert.ThrowsAsync<UserException>(() => session.SetLanguageAsync("de"));
        }
        finally
        {
            await session.DisposeAsync();
            try { Directory.Delete(data, true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task Session_errors_carry_a_code_and_a_translated_message()
    {
        var data = Path.Combine(Path.GetTempPath(), "astrohub-session-" + Guid.NewGuid().ToString("N"));
        var session = new Session(new HubOptions { DataFolder = data, Simulated = true }, NullLogger<Session>.Instance, new ServerTexts(I18nFolder()));
        try
        {
            session.Profile.Language = "en";
            var ex = await Assert.ThrowsAsync<UserException>(() => session.PreviewAsync(1, DeviceRole.Main, CancellationToken.None));
            Assert.Equal(MessageCodes.ErrorNoCamera, ex.Code);
            Assert.DoesNotContain("msg.", ex.Message);
            Assert.DoesNotContain("Aucune", ex.Message);
        }
        finally
        {
            await session.DisposeAsync();
            try { Directory.Delete(data, true); } catch (IOException) { }
        }
    }
}
