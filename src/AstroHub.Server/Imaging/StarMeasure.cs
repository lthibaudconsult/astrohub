// Licensed under the Mozilla Public License 2.0.
namespace AstroHub.Server.Imaging;

/// <summary>Nombre d'étoiles détectées et HFR médian (en pixels de l'image d'origine).</summary>
public sealed record StarStats(int StarCount, double? MedianHfr);

/// <summary>
/// Détection d'étoiles simple et robuste : seuil médiane + 5 σ (σ estimé par MAD),
/// taches 4-connexes de 3 à 2 000 pixels ne touchant pas le bord, HFR = Σ(flux·r)/Σflux.
/// </summary>
public static class StarMeasure
{
    private const int MaxSide = 1024;
    private const int MinBlob = 3, MaxBlob = 2000;
    public static readonly StarStats None = new(0, null);

    public static StarStats Measure(float[] pixels, int width, int height)
    {
        if (pixels is null || width < 3 || height < 3 || pixels.Length < width * height) return None;

        int f = Math.Max(1, (int)Math.Ceiling(Math.Max(width, height) / (double)MaxSide));
        var (img, w, h) = f == 1 ? (pixels, width, height) : Bin(pixels, width, height, f);
        if (w < 3 || h < 3) return None;

        var sorted = (float[])img.Clone();
        Array.Sort(sorted);
        double median = Median(sorted);
        var dev = new float[sorted.Length];
        for (int i = 0; i < dev.Length; i++) dev[i] = (float)Math.Abs(sorted[i] - median);
        Array.Sort(dev);
        double noise = Math.Max(1.4826 * Median(dev), 1.0);
        double threshold = median + 5 * noise;

        var visited = new bool[w * h];
        var stack = new Stack<int>();
        var blob = new List<int>();
        var hfrs = new List<double>();

        for (int start = 0; start < img.Length; start++)
        {
            if (visited[start] || img[start] <= threshold) continue;
            blob.Clear();
            bool touchesEdge = false;
            visited[start] = true;
            stack.Push(start);
            while (stack.Count > 0)
            {
                int p = stack.Pop();
                blob.Add(p);
                int x = p % w, y = p / w;
                if (x == 0 || y == 0 || x == w - 1 || y == h - 1) touchesEdge = true;
                if (x > 0) Visit(p - 1);
                if (x < w - 1) Visit(p + 1);
                if (y > 0) Visit(p - w);
                if (y < h - 1) Visit(p + w);
            }
            if (touchesEdge || blob.Count < MinBlob || blob.Count > MaxBlob) continue;

            double sum = 0, sx = 0, sy = 0;
            foreach (int p in blob)
            {
                double fl = img[p] - median;
                sum += fl; sx += fl * (p % w); sy += fl * (p / w);
            }
            if (sum <= 0) continue;
            double cx = sx / sum, cy = sy / sum, acc = 0;
            foreach (int p in blob)
            {
                double dx = p % w - cx, dy = p / w - cy;
                acc += (img[p] - median) * Math.Sqrt(dx * dx + dy * dy);
            }
            double hfr = acc / sum * f;
            if (double.IsFinite(hfr)) hfrs.Add(hfr);
        }

        if (hfrs.Count == 0) return None;
        hfrs.Sort();
        int n = hfrs.Count;
        double med = n % 2 == 1 ? hfrs[n / 2] : (hfrs[n / 2 - 1] + hfrs[n / 2]) / 2;
        return new StarStats(n, med);

        void Visit(int q)
        {
            if (visited[q] || img[q] <= threshold) return;
            visited[q] = true;
            stack.Push(q);
        }
    }

    private static double Median(float[] sorted)
    {
        int n = sorted.Length;
        return n % 2 == 1 ? sorted[n / 2] : (sorted[n / 2 - 1] + (double)sorted[n / 2]) / 2;
    }

    private static (float[] img, int w, int h) Bin(float[] src, int width, int height, int f)
    {
        int w = width / f, h = height / f;
        var dst = new float[w * h];
        float inv = 1f / (f * f);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float s = 0;
                for (int dy = 0; dy < f; dy++)
                {
                    int row = (y * f + dy) * width + x * f;
                    for (int dx = 0; dx < f; dx++) s += src[row + dx];
                }
                dst[y * w + x] = s * inv;
            }
        return (dst, w, h);
    }
}
