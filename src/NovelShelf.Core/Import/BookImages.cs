using System.Security.Cryptography;
using NovelShelf.Comics;

namespace NovelShelf.Core.Import;

internal sealed class BookImages
{
    public const int MaxSize = 50 * 1024 * 1024;
    private const long MaxPixels = 40_000_000;
    private readonly Dictionary<string, string> _names = [];
    private long _room = 150 * 1024 * 1024;

    public Dictionary<string, byte[]> Kept { get; } = [];

    public HashSet<string> Skipped { get; init; } = [];

    public string? Keep(string path, Func<byte[]?> read)
    {
        if (_names.TryGetValue(path, out var known))
            return known;
        if (Skipped.Contains(path) || Shrink(read) is not var (name, jpeg) || (!Kept.ContainsKey(name) && jpeg.Length > _room))
        {
            Skipped.Add(path);
            return null;
        }
        if (Kept.TryAdd(name, jpeg))
            _room -= jpeg.Length;
        return _names[path] = name;
    }

    // O nome vem do conteúdo: ao trocar o arquivo do livro, uma figura nova com o mesmo caminho não pode ficar com a antiga.
    private static (string Name, byte[] Jpeg)? Shrink(Func<byte[]?> read)
    {
        try
        {
            return read() is { } image && CoverImage.PixelCount(image) is > 0 and <= MaxPixels
                && CoverImage.ToJpegWithin(image, KindleProfile.All.Max(p => p.Width), KindleProfile.All.Max(p => p.Height)) is { } jpeg
                ? (Convert.ToHexStringLower(SHA256.HashData(image))[..32] + ".jpg", jpeg)
                : null;
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException)
        {
            return null;
        }
    }
}
