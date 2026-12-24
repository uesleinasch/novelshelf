using NovelShelf.Comics;
using NovelShelf.Core.Import;

namespace NovelShelf.Core.Library;

public sealed class CoverCache(AppPaths paths)
{
    public string PathFor(long workId) => Path.Combine(paths.Covers, $"{workId}.jpg");

    private string SourcePathFor(long workId) => Path.Combine(paths.Covers, $"{workId}.src");

    public byte[]? TryRead(long workId, Uri? source)
    {
        var file = PathFor(workId);
        if (!File.Exists(file))
            return null;
        if (source is not null)
        {
            var sourceFile = SourcePathFor(workId);
            if (!File.Exists(sourceFile) || File.ReadAllText(sourceFile).Trim() != source.ToString())
                return null;
        }
        return File.ReadAllBytes(file);
    }

    public void Save(long workId, Uri? source, byte[] jpeg)
    {
        Directory.CreateDirectory(paths.Covers);
        Write(PathFor(workId), jpeg);
        if (source is null)
            File.Delete(SourcePathFor(workId));
        else
            File.WriteAllText(SourcePathFor(workId), source.ToString());
    }

    public void Forget(long workId)
    {
        File.Delete(PathFor(workId));
        File.Delete(SourcePathFor(workId));
    }

    // Pelo book_id: o SQLite reaproveita o id de uma obra removida, e a capa que sobrasse no disco iria para a obra nova.
    public string OwnPathFor(string bookId) => Path.Combine(paths.Covers, $"{bookId}.jpg");

    public bool HasOwn(string bookId) => File.Exists(OwnPathFor(bookId));

    public byte[]? TryReadOwn(string bookId) => HasOwn(bookId) ? File.ReadAllBytes(OwnPathFor(bookId)) : null;

    public void SaveOwn(string bookId, byte[] jpeg)
    {
        Directory.CreateDirectory(paths.Covers);
        Write(OwnPathFor(bookId), jpeg);
    }

    public void ForgetOwn(string bookId) => File.Delete(OwnPathFor(bookId));

    public static byte[] ReadImage(string path)
    {
        if (new FileInfo(path).Length <= BookImages.MaxSize
            && File.ReadAllBytes(path) is var image && CoverImage.PixelCount(image) is > 0 and <= BookImages.MaxPixels
            && CoverImage.ToJpegWithin(image, KindleProfile.All.Max(p => p.Width), KindleProfile.All.Max(p => p.Height)) is { } jpeg)
            return jpeg;
        throw new InvalidOperationException($"Não deu para usar {Path.GetFileName(path)} como capa. Escolha uma imagem JPG, PNG ou WebP de até 50 MB e 40 megapixels.");
    }

    private static void Write(string file, byte[] content)
    {
        var temp = file + ".tmp";
        File.WriteAllBytes(temp, content);
        File.Move(temp, file, overwrite: true);
    }
}
