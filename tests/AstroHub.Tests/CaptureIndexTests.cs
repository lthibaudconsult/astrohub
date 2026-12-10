// Licensed under the Mozilla Public License 2.0.
using AstroHub.Server;

namespace AstroHub.Tests;

public sealed class CaptureIndexTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "astrohub-captures-" + Guid.NewGuid().ToString("N"));
    private static readonly byte[] Thumb = [0x89, 0x50, 0x4E, 0x47, 1, 2, 3];

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static CaptureEntry Entry(string target, bool preview = false, string? path = "x.fits") =>
        new(0, DateTimeOffset.UtcNow, target, "Main", "Ha", "Light", 120, 100, preview ? null : path, 812, 2.4, 37, preview);

    [Fact]
    public void Add_assigns_increasing_ids_and_lists_newest_first()
    {
        var index = new CaptureIndex(_root);
        var a = index.Add(Entry("M31"), Thumb);
        var b = index.Add(Entry("M42"), Thumb);
        Assert.True(b.Id > a.Id);
        Assert.Equal(new[] { "M42", "M31" }, index.List(50, null).Select(e => e.Target));
        Assert.Equal(Thumb, index.Thumb(a.Id));
    }

    [Fact]
    public void Persists_saved_frames_across_restart()
    {
        var first = new CaptureIndex(_root);
        first.Add(Entry("M31"), Thumb);
        var last = first.Add(Entry("M42"), Thumb);

        var again = new CaptureIndex(_root);
        Assert.Equal(new[] { "M42", "M31" }, again.List(50, null).Select(e => e.Target));
        Assert.Equal(Thumb, again.Thumb(last.Id));
        Assert.True(again.Add(Entry("M45"), Thumb).Id > last.Id);
    }

    [Fact]
    public void Previews_stay_in_memory_and_are_capped_at_20()
    {
        var index = new CaptureIndex(_root);
        for (int i = 0; i < 25; i++) index.Add(Entry("p" + i, preview: true), Thumb, [1, 2, 3]);
        var listed = index.List(100, null);
        Assert.Equal(20, listed.Count);
        Assert.Equal("p24", listed[0].Target);
        Assert.Equal(new byte[] { 1, 2, 3 }, index.PreviewPng(listed[0].Id));
        var file = Path.Combine(_root, "index.jsonl");
        Assert.True(!File.Exists(file) || File.ReadAllText(file).Trim().Length == 0);
    }

    [Fact]
    public void Index_is_capped_at_max_entries()
    {
        var index = new CaptureIndex(_root, maxEntries: 5);
        var added = Enumerable.Range(0, 8).Select(i => index.Add(Entry("t" + i), Thumb)).ToList();
        Assert.Equal(5, index.List(100, null).Count);
        foreach (var old in added.Take(3))
        {
            Assert.Null(index.Get(old.Id));
            Assert.False(File.Exists(Path.Combine(_root, ".thumbs", old.Id + ".png")));
        }
        Assert.Equal(5, new CaptureIndex(_root, maxEntries: 5).List(100, null).Count);
    }

    [Fact]
    public void Skips_a_corrupted_line()
    {
        var index = new CaptureIndex(_root);
        index.Add(Entry("M31"), Thumb);
        index.Add(Entry("M42"), Thumb);
        File.AppendAllText(Path.Combine(_root, "index.jsonl"), "{\"id\":");

        var again = new CaptureIndex(_root);
        Assert.Equal(new[] { "M42", "M31" }, again.List(50, null).Select(e => e.Target));
        Assert.NotNull(again.Add(Entry("M45"), Thumb));
    }

    [Fact]
    public void PreviewPng_returns_null_when_the_fits_is_gone()
    {
        var index = new CaptureIndex(_root);
        var e = index.Add(Entry("M31", path: Path.Combine(_root, "missing.fits")), Thumb);
        Assert.Null(index.PreviewPng(e.Id));
        Assert.Null(index.PreviewPng(9999));
        Assert.Equal(Thumb, index.Thumb(e.Id));
    }

    [Fact]
    public void List_before_pages_backwards()
    {
        var index = new CaptureIndex(_root);
        var ids = Enumerable.Range(0, 6).Select(i => index.Add(Entry("t" + i), Thumb).Id).ToList();
        var page1 = index.List(2, null);
        var page2 = index.List(2, page1[^1].Id);
        Assert.Equal(new[] { ids[5], ids[4] }, page1.Select(e => e.Id));
        Assert.Equal(new[] { ids[3], ids[2] }, page2.Select(e => e.Id));
    }
}
