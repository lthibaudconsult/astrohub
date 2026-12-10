// Licensed under the Mozilla Public License 2.0.
using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;

namespace AstroHub.Server.Imaging;

public sealed record ImageStats(int Width, int Height, double Median, double Min, double Max);

/// <summary>Turns a FITS frame into a stretched 8-bit PNG preview for clients (never ship raw FITS to a phone).</summary>
public static class FitsPreview
{
    public static (byte[] Png, ImageStats Stats) ToPng(byte[] fits, int maxWidth = 1280)
    {
        var (w, h, pixels) = Read(fits);
        var step = Math.Max(1, (int)Math.Ceiling(w / (double)maxWidth));
        int ow = w / step, oh = h / step;
        var small = new float[ow * oh];
        for (var y = 0; y < oh; y++)
            for (var x = 0; x < ow; x++)
            {
                double sum = 0;
                for (var dy = 0; dy < step; dy++)
                    for (var dx = 0; dx < step; dx++)
                        sum += pixels[(y * step + dy) * w + x * step + dx];
                small[y * ow + x] = (float)(sum / (step * step));
            }

        var sorted = (float[])small.Clone();
        Array.Sort(sorted);
        double median = sorted[sorted.Length / 2], min = sorted[0], max = sorted[^1];
        var dev = new float[sorted.Length];
        for (var i = 0; i < dev.Length; i++) dev[i] = Math.Abs(sorted[i] - (float)median);
        Array.Sort(dev);
        var mad = Math.Max(dev[dev.Length / 2] * 1.4826, 1e-6);

        // Screen transfer function similar to PixInsight's auto-stretch.
        var black = Math.Max(min, median - 2.8 * mad);
        var range = Math.Max(max - black, 1e-6);
        var m = Mtf(0.25, (median - black) / range);
        var bytes = new byte[ow * oh];
        for (var i = 0; i < bytes.Length; i++)
        {
            var v = Math.Clamp((small[i] - black) / range, 0, 1);
            bytes[i] = (byte)Math.Round(255 * Mtf(m, v));
        }
        return (EncodePng(ow, oh, bytes), new ImageStats(w, h, median, min, max));
    }

    private static double Mtf(double m, double x) =>
        x <= 0 ? 0 : x >= 1 ? 1 : (m - 1) * x / ((2 * m - 1) * x - m);

    public static (int Width, int Height, float[] Pixels) Read(byte[] fits)
    {
        var header = new Dictionary<string, string>();
        var offset = 0;
        var end = false;
        while (!end && offset + 2880 <= fits.Length)
        {
            for (var c = 0; c < 36; c++)
            {
                var card = System.Text.Encoding.ASCII.GetString(fits, offset + c * 80, 80);
                var key = card[..8].Trim();
                if (key == "END") { end = true; break; }
                if (card.Length > 10 && card[8] == '=')
                {
                    var value = card[10..];
                    var slash = value.IndexOf('/');
                    if (slash >= 0 && !value.TrimStart().StartsWith('\'')) value = value[..slash];
                    header[key] = value.Trim().Trim('\'').Trim();
                }
            }
            offset += 2880;
        }
        if (!end) throw new InvalidDataException("Not a FITS file (no END card).");
        int bitpix = int.Parse(header["BITPIX"], CultureInfo.InvariantCulture);
        int w = int.Parse(header["NAXIS1"], CultureInfo.InvariantCulture);
        int h = int.Parse(header["NAXIS2"], CultureInfo.InvariantCulture);
        double bzero = header.TryGetValue("BZERO", out var bz) ? double.Parse(bz, CultureInfo.InvariantCulture) : 0;
        double bscale = header.TryGetValue("BSCALE", out var bs) ? double.Parse(bs, CultureInfo.InvariantCulture) : 1;
        var px = new float[w * h];
        var data = fits.AsSpan(offset);
        for (var i = 0; i < px.Length; i++)
        {
            double raw = bitpix switch
            {
                8 => data[i],
                16 => BinaryPrimitives.ReadInt16BigEndian(data.Slice(i * 2, 2)),
                32 => BinaryPrimitives.ReadInt32BigEndian(data.Slice(i * 4, 4)),
                -32 => BinaryPrimitives.ReadSingleBigEndian(data.Slice(i * 4, 4)),
                -64 => BinaryPrimitives.ReadDoubleBigEndian(data.Slice(i * 8, 8)),
                _ => throw new NotSupportedException($"BITPIX {bitpix}"),
            };
            px[i] = (float)(bzero + bscale * raw);
        }
        return (w, h, px);
    }

    // ---- minimal PNG encoder (grayscale, 8-bit) ----
    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    private static uint Crc(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in type) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        foreach (var b in data) c = CrcTable[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    public static byte[] EncodePng(int w, int h, byte[] gray)
    {
        using var ms = new MemoryStream();
        ms.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 });
        void Chunk(string type, byte[] data)
        {
            Span<byte> len = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
            ms.Write(len);
            var t = System.Text.Encoding.ASCII.GetBytes(type);
            ms.Write(t);
            ms.Write(data);
            BinaryPrimitives.WriteUInt32BigEndian(len, Crc(t, data));
            ms.Write(len);
        }
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(0), (uint)w);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)h);
        ihdr[8] = 8; ihdr[9] = 0; // 8-bit grayscale
        Chunk("IHDR", ihdr);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
                for (var y = 0; y < h; y++) { z.WriteByte(0); z.Write(gray, y * w, w); }
            Chunk("IDAT", raw.ToArray());
        }
        Chunk("IEND", Array.Empty<byte>());
        return ms.ToArray();
    }
}
