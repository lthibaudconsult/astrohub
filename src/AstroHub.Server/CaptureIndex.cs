// Licensed under the Mozilla Public License 2.0.
using System.Text.Json;
using AstroHub.Server.Imaging;

namespace AstroHub.Server;

/// <summary>Une capture de l'historique : pose enregistrée sur disque, ou aperçu gardé en mémoire.</summary>
public sealed record CaptureEntry(long Id, DateTimeOffset Time, string Target, string Role, string? Filter, string ImageType,
    double ExposureSeconds, int? Gain, string? Path, double Median, double? Hfr, int Stars, bool Preview);

/// <summary>
/// Historique des images. Poses enregistrées : une ligne JSON par entrée dans <c>index.jsonl</c> et une vignette
/// dans <c>.thumbs/&lt;id&gt;.png</c>. Aperçus : en mémoire seulement, bornés à <paramref name="maxPreviews"/>.
/// </summary>
public sealed class CaptureIndex
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private readonly string _root, _indexFile, _thumbs;
    private readonly int _maxEntries, _maxPreviews;
    private readonly List<CaptureEntry> _saved = new();
    private readonly LinkedList<(CaptureEntry Entry, byte[] Thumb, byte[]? Png)> _previews = new();
    private long _nextId = 1;

    public CaptureIndex(string capturesRoot, int maxEntries = 5000, int maxPreviews = 20)
    {
        _root = capturesRoot;
        _indexFile = System.IO.Path.Combine(capturesRoot, "index.jsonl");
        _thumbs = System.IO.Path.Combine(capturesRoot, ".thumbs");
        _maxEntries = Math.Max(1, maxEntries);
        _maxPreviews = Math.Max(1, maxPreviews);
        Load();
    }

    public CaptureEntry Add(CaptureEntry entry, byte[] thumbPng, byte[]? previewPng = null)
    {
        lock (_gate)
        {
            var e = entry with { Id = _nextId++ };
            if (e.Preview)
            {
                _previews.AddLast((e, thumbPng, previewPng));
                while (_previews.Count > _maxPreviews) _previews.RemoveFirst();
                return e;
            }
            Directory.CreateDirectory(_thumbs);
            File.WriteAllBytes(ThumbPath(e.Id), thumbPng);
            _saved.Add(e);
            if (_saved.Count > _maxEntries)
            {
                var dropped = _saved.Take(_saved.Count - _maxEntries).ToList();
                _saved.RemoveRange(0, dropped.Count);
                foreach (var d in dropped) TryDelete(ThumbPath(d.Id));
                File.WriteAllLines(_indexFile, _saved.Select(s => JsonSerializer.Serialize(s, Json)));
            }
            else
            {
                File.AppendAllText(_indexFile, JsonSerializer.Serialize(e, Json) + "\n");
            }
            return e;
        }
    }

    /// <summary>Entrées les plus récentes d'abord ; <paramref name="before"/> pagine vers le passé.</summary>
    public IReadOnlyList<CaptureEntry> List(int limit, long? before)
    {
        lock (_gate)
            return _saved.Concat(_previews.Select(p => p.Entry))
                .Where(e => before is null || e.Id < before)
                .OrderByDescending(e => e.Id)
                .Take(Math.Clamp(limit, 1, 500))
                .ToList();
    }

    public CaptureEntry? Get(long id)
    {
        lock (_gate)
            return _saved.Find(e => e.Id == id) ?? FindPreview(id)?.Entry;
    }

    public byte[]? Thumb(long id)
    {
        lock (_gate)
        {
            if (FindPreview(id) is { } p) return p.Thumb;
            if (_saved.Find(e => e.Id == id) is null) return null;
        }
        try { return File.ReadAllBytes(ThumbPath(id)); }
        catch (IOException) { return null; }
    }

    /// <summary>Image complète : gardée en mémoire pour un aperçu, régénérée depuis le FITS sinon (null s'il a disparu).</summary>
    public byte[]? PreviewPng(long id)
    {
        string? path;
        lock (_gate)
        {
            if (FindPreview(id) is { } p) return p.Png;
            path = _saved.Find(e => e.Id == id)?.Path;
        }
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
        try { return FitsPreview.ToPng(File.ReadAllBytes(path)).Png; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or IndexOutOfRangeException or ArgumentException) { return null; }
    }

    private (CaptureEntry Entry, byte[] Thumb, byte[]? Png)? FindPreview(long id)
    {
        foreach (var p in _previews) if (p.Entry.Id == id) return p;
        return null;
    }

    private string ThumbPath(long id) => System.IO.Path.Combine(_thumbs, id + ".png");

    private void Load()
    {
        if (!File.Exists(_indexFile)) return;
        foreach (var line in File.ReadLines(_indexFile))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                if (JsonSerializer.Deserialize<CaptureEntry>(line, Json) is { } e && e.Id > 0) _saved.Add(e with { Preview = false });
            }
            catch (JsonException) { /* ligne tronquée (coupure de courant) : ignorée */ }
        }
        _saved.Sort((a, b) => a.Id.CompareTo(b.Id));
        if (_saved.Count > 0) _nextId = _saved[^1].Id + 1;
        if (_saved.Count > _maxEntries) _saved.RemoveRange(0, _saved.Count - _maxEntries);
        // Réécrit un index propre : élimine la ligne tronquée pour que les ajouts suivants restent lisibles.
        File.WriteAllLines(_indexFile, _saved.Select(s => JsonSerializer.Serialize(s, Json)));
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
