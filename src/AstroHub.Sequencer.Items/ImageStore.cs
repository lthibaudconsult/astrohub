// Licensed under the Mozilla Public License 2.0.
using AstroHub.Equipment;

namespace AstroHub.Sequencer.Items;

public sealed record ImageMetadata(string Target, DeviceRole Role, string ImageType, int Index, string? Filter = null, int? Gain = null);

public interface IImageStore
{
    Task<string> SaveAsync(ImageFrame frame, ImageMetadata metadata, CancellationToken token = default);
}

/// <summary>Saves frames as {root}/{target}/{role}/{type}_{utc}_{index}{ext}.</summary>
public sealed class FileImageStore(string root) : IImageStore
{
    public async Task<string> SaveAsync(ImageFrame frame, ImageMetadata m, CancellationToken token = default)
    {
        var folder = Path.Combine(root, Safe(m.Target), m.Role.ToString());
        Directory.CreateDirectory(folder);
        var ext = string.IsNullOrEmpty(frame.Format) ? ".fits" : frame.Format;
        var path = Path.Combine(folder, $"{Safe(m.ImageType)}_{frame.StartedUtc:yyyyMMdd-HHmmss}_{frame.ExposureSeconds:0.###}s_{m.Index:0000}{ext}");
        await File.WriteAllBytesAsync(path, frame.Data, token);
        return path;
    }

    private static string Safe(string s) =>
        string.Concat((string.IsNullOrWhiteSpace(s) ? "untitled" : s).Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c));
}

/// <summary>Keeps frames in memory (tests).</summary>
public sealed class MemoryImageStore : IImageStore
{
    public List<(ImageFrame Frame, ImageMetadata Meta)> Saved { get; } = new();
    public Task<string> SaveAsync(ImageFrame frame, ImageMetadata metadata, CancellationToken token = default)
    {
        lock (Saved) Saved.Add((frame, metadata));
        return Task.FromResult($"memory://{metadata.Target}/{metadata.Role}/{metadata.Index}");
    }
}
