// Licensed under the Mozilla Public License 2.0.
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AstroHub.Server;

/// <summary>
/// Gabarits de messages chargés depuis <c>i18n/&lt;langue&gt;.json</c> (dictionnaire plat clé → texte).
/// Les <c>{nom}</c> sont remplis par les arguments ; les nombres suivent la langue (0,4 en français).
/// </summary>
public sealed class ServerTexts
{
    public const string DefaultLanguage = "fr";
    private readonly Dictionary<string, IReadOnlyDictionary<string, string>> _dictionaries = new(StringComparer.OrdinalIgnoreCase);

    public ServerTexts(string i18nFolder)
    {
        if (!Directory.Exists(i18nFolder)) return;
        foreach (var file in Directory.EnumerateFiles(i18nFolder, "*.json"))
        {
            try
            {
                var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file));
                if (dict != null) _dictionaries[Path.GetFileNameWithoutExtension(file)] = dict;
            }
            catch (JsonException) { /* dictionnaire illisible : ignoré, les codes restent affichés */ }
        }
    }

    public IReadOnlyCollection<string> Languages => _dictionaries.Keys;

    /// <summary>Texte du code dans la langue demandée (repli : français) ; code inconnu → le code lui-même.</summary>
    public string Format(string language, string code, IReadOnlyDictionary<string, object?>? args)
    {
        var lang = _dictionaries.ContainsKey(language ?? "") ? language! : DefaultLanguage;
        if (!_dictionaries.TryGetValue(lang, out var dict) || !dict.TryGetValue(code, out var template)) return code;
        if (args is null || args.Count == 0 || template.IndexOf('{') < 0) return template;

        var culture = CultureInfo.GetCultureInfo(lang);
        var sb = new StringBuilder(template.Length + 16);
        for (var i = 0; i < template.Length; i++)
        {
            var close = template[i] == '{' ? template.IndexOf('}', i + 1) : -1;
            if (close > i && args.TryGetValue(template[(i + 1)..close], out var value))
            {
                sb.Append(value switch
                {
                    null => "",
                    IFormattable f => f.ToString(null, culture),
                    _ => value.ToString(),
                });
                i = close;
            }
            else sb.Append(template[i]);
        }
        return sb.ToString();
    }
}

/// <summary>Erreur destinée à l'utilisateur : code + arguments (traduits par le client), message déjà traduit en repli.</summary>
public sealed class UserException(string code, IReadOnlyDictionary<string, object?>? args, string message)
    : InvalidOperationException(message)
{
    public string Code { get; } = code;
    public IReadOnlyDictionary<string, object?>? Args { get; } = args;
}
