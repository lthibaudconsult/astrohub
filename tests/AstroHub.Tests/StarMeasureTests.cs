// Licensed under the Mozilla Public License 2.0.
using AstroHub.Server.Imaging;

namespace AstroHub.Tests;

public class StarMeasureTests
{
    // Fond 100 + bruit gaussien sigma 3, étoiles gaussiennes d'amplitude 3000 sur une grille régulière.
    private static float[] Synthetic(int w, int h, int stars, double sigma, int seed = 7)
    {
        var rnd = new Random(seed);
        var px = new float[w * h];
        for (int i = 0; i < px.Length; i++)
        {
            double u1 = 1 - rnd.NextDouble(), u2 = rnd.NextDouble();
            px[i] = (float)(100 + 3 * Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2));
        }
        int cols = 4, rows = (stars + cols - 1) / cols;
        int n = 0;
        for (int r = 0; r < rows && n < stars; r++)
            for (int c = 0; c < cols && n < stars; c++, n++)
            {
                double cx = (c + 0.5) * w / cols + 0.3, cy = (r + 0.5) * h / rows + 0.6;
                int rad = (int)Math.Ceiling(sigma * 6);
                for (int y = (int)cy - rad; y <= (int)cy + rad; y++)
                    for (int x = (int)cx - rad; x <= (int)cx + rad; x++)
                    {
                        if (x < 0 || y < 0 || x >= w || y >= h) continue;
                        double d2 = (x - cx) * (x - cx) + (y - cy) * (y - cy);
                        px[y * w + x] += (float)(3000 * Math.Exp(-d2 / (2 * sigma * sigma)));
                    }
            }
        return px;
    }

    [Fact]
    public void Counts_synthetic_gaussian_stars_and_reports_their_hfr()
    {
        var s = StarMeasure.Measure(Synthetic(640, 480, stars: 12, sigma: 2.0), 640, 480);
        Assert.InRange(s.StarCount, 11, 12);
        Assert.NotNull(s.MedianHfr);
        Assert.InRange(s.MedianHfr!.Value, 1.9, 2.9);
    }

    [Fact]
    public void Wider_stars_give_a_larger_hfr()
    {
        var narrow = StarMeasure.Measure(Synthetic(640, 480, 12, 2.0), 640, 480);
        var wide = StarMeasure.Measure(Synthetic(640, 480, 12, 4.0), 640, 480);
        Assert.True(wide.MedianHfr > narrow.MedianHfr, $"{wide.MedianHfr} <= {narrow.MedianHfr}");
    }

    [Fact]
    public void Large_images_are_downsampled_but_hfr_stays_in_full_resolution_pixels()
    {
        var s = StarMeasure.Measure(Synthetic(2560, 1920, 12, 6.0), 2560, 1920);
        Assert.InRange(s.StarCount, 11, 12);
        Assert.InRange(s.MedianHfr!.Value, 5.5, 9.0);
    }

    [Fact]
    public void Flat_image_has_no_stars()
    {
        var px = Enumerable.Repeat(100f, 320 * 240).ToArray();
        var s = StarMeasure.Measure(px, 320, 240);
        Assert.Equal(0, s.StarCount);
        Assert.Null(s.MedianHfr);
    }

    [Fact]
    public void Saturated_image_does_not_throw()
    {
        var px = Enumerable.Repeat(65535f, 320 * 240).ToArray();
        var s = StarMeasure.Measure(px, 320, 240);
        Assert.Equal(0, s.StarCount);
        Assert.Null(s.MedianHfr);
    }

    [Fact]
    public void Tiny_image_does_not_throw()
    {
        var s = StarMeasure.Measure(new float[16], 4, 4);
        Assert.Equal(0, s.StarCount);
        Assert.Null(s.MedianHfr);
    }
}
