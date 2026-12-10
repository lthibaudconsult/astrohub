// Licensed under the Mozilla Public License 2.0.
using AstroHub.Server;

namespace AstroHub.Tests;

public class LayoutTests
{
    [Fact]
    public void Normalized_clamps_sizes_to_the_12_column_grid()
    {
        var book = new LayoutBook { Wide = [new("image", -3, -2, 40, 0), new("log", 10, 0, 6, 3)] };
        var n = book.Normalized().Wide!;
        Assert.Equal(new BlockPlacement("image", 0, 0, 12, 1), n[0]);
        Assert.Equal(6, n[1].W);
        Assert.True(n[1].X + n[1].W <= 12, $"X={n[1].X} W={n[1].W}");
        Assert.All(n, p => Assert.InRange(p.X, 0, 11));
    }

    [Fact]
    public void Normalized_drops_duplicate_ids_keeping_the_first()
    {
        var book = new LayoutBook { Narrow = [new("image", 0, 0, 12, 4), new("image", 0, 5, 6, 2), new("log", 0, 9, 12, 3)] };
        var n = book.Normalized().Narrow!;
        Assert.Equal(new[] { "image", "log" }, n.Select(p => p.Id));
        Assert.Equal(4, n[0].H);
    }

    [Fact]
    public void Normalized_drops_blank_ids()
    {
        var book = new LayoutBook { Wide = [new("", 0, 0, 4, 4), new("  ", 0, 0, 4, 4), new("guiding", 0, 0, 4, 4)] };
        Assert.Equal(new[] { "guiding" }, book.Normalized().Wide!.Select(p => p.Id));
    }

    [Fact]
    public void Normalized_keeps_a_missing_layout_as_factory_default()
    {
        var n = new LayoutBook().Normalized();
        Assert.Null(n.Wide);
        Assert.Null(n.Narrow);
    }

    [Fact]
    public void Round_trips_through_JsonStore()
    {
        var path = Path.Combine(Path.GetTempPath(), "astrohub-layout-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new JsonStore<LayoutBook>(path, () => new LayoutBook());
            store.Save(new LayoutBook { Wide = [new("image", 0, 0, 8, 6), new("log", 8, 0, 4, 3, Hidden: true)] });
            var back = new JsonStore<LayoutBook>(path, () => new LayoutBook()).Load();
            Assert.Equal(new[] { new BlockPlacement("image", 0, 0, 8, 6), new BlockPlacement("log", 8, 0, 4, 3, true) }, back.Wide);
            Assert.Null(back.Narrow);
        }
        finally { File.Delete(path); }
    }
}
