using System.Security.Cryptography;
using System.Text;
using NovelShelf.Comics;

namespace NovelShelf.Core.Import;

internal sealed class BookImages
{
    public const int MaxSize = 50 * 1024 * 1024;
    private const long MaxPixels = 40_000_000;
    private long _room = 150 * 1024 * 1024;

    public Dictionary<string, byte[]> Kept { get; } = [];

    public HashSet<string> Skipped { get; init; } = [];

    public string? Keep(string path, Func<byte[]?> read)
    {
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32] + ".jpg";
        if (Kept.ContainsKey(name))
            return name;
        if (Skipped.Contains(path) || Shrink(read) is not { } jpeg || jpeg.Length > _room)
        {
            Skipped.Add(path);
            return null;
        }
        _room -= jpeg.Length;
        Kept[name] = jpeg;
        return name;
    }

    private static byte[]? Shrink(Func<byte[]?> read)
    {
        try
        {
            return read() is { } image && CoverImage.PixelCount(image) is > 0 and <= MaxPixels
                ? CoverImage.ToJpegWithin(image, KindleProfile.All.Max(p => p.Width), KindleProfile.All.Max(p => p.Height))
                : null;
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException)
        {
            return null;
        }
    }
}
