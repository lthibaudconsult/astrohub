// Licensed under the Mozilla Public License 2.0.
namespace AstroHub.Server;

/// <summary>Position d'un bloc du tableau de bord sur la grille de 12 colonnes.</summary>
public sealed record BlockPlacement(string Id, int X, int Y, int W, int H, bool Hidden = false);

/// <summary>
/// Dispositions enregistrées du tableau de bord : écran large et écran étroit.
/// Une liste <c>null</c> signifie « disposition d'usine », définie côté client.
/// </summary>
public sealed class LayoutBook
{
    public const int Columns = 12;
    public const int MaxRows = 48;

    public List<BlockPlacement>? Wide { get; set; }
    public List<BlockPlacement>? Narrow { get; set; }

    /// <summary>Copie bornée à la grille, sans identifiant vide ni doublon (le premier gagne).</summary>
    public LayoutBook Normalized() => new() { Wide = Clean(Wide), Narrow = Clean(Narrow) };

    private static List<BlockPlacement>? Clean(List<BlockPlacement>? list)
    {
        if (list is null) return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<BlockPlacement>();
        foreach (var p in list)
        {
            if (p is null || string.IsNullOrWhiteSpace(p.Id) || !seen.Add(p.Id)) continue;
            var w = Math.Clamp(p.W, 1, Columns);
            var x = Math.Clamp(p.X, 0, Columns - w);
            var h = Math.Clamp(p.H, 1, MaxRows);
            var y = Math.Max(0, p.Y);
            result.Add(p with { X = x, Y = y, W = w, H = h });
        }
        return result;
    }
}
