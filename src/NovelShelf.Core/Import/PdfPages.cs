using NovelShelf.Core.Comics;
using PDFtoImage;
using PDFtoImage.Exceptions;
using SkiaSharp;

namespace NovelShelf.Core.Import;

// O PDFtoImage declara Windows, Linux e macOS com versão mínima; o app só roda nos dois primeiros.
#pragma warning disable CA1416

public static class PdfPages
{
    private const int MaxPages = 5_000;
    private const int MaxSide = 3_000;
    private const int StripWidth = 1_600;
    private const int StripHeight = 20_000;
    private const float MaxScale = 300 / 72f;
    private const int ChapterPages = 50;

    public static ComicFileInfo Inspect(string path) => Open(path, pdf =>
    {
        var pages = Conversion.GetPageCount(pdf, leaveOpen: true);
        if (pages == 0)
            throw new InvalidOperationException("Este arquivo não tem páginas.");
        if (pages > MaxPages)
            throw new InvalidOperationException($"Este PDF tem mais de {MaxPages} páginas.");
        var (series, title, number) = ComicArchive.ParseName(path);
        return new ComicFileInfo(series, title, number ?? 0, null, false);
    });

    internal static IReadOnlyList<ExtractedChapter> Extract(string path, string title, string target, IProgress<string>? progress, CancellationToken ct) => Open(path, pdf =>
    {
        var sizes = Conversion.GetPageSizes(pdf, leaveOpen: true);
        var chapters = new List<ExtractedChapter>();
        for (var first = 0; first < sizes.Count; first += ChapterPages)
        {
            var count = Math.Min(ChapterPages, sizes.Count - first);
            var output = Path.Combine(target, first.ToString());
            Directory.CreateDirectory(output);
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"página {first + i + 1} de {sizes.Count}");
                File.WriteAllBytes(Path.Combine(output, $"{i:D5}.jpg"), Render(pdf, first + i, sizes[first + i]));
            }
            chapters.Add(new ExtractedChapter($"paginas-{first + 1}",
                sizes.Count <= ChapterPages ? title : $"{title} — páginas {first + 1} a {first + count}", output, count));
        }
        return chapters;
    });

    private static byte[] Render(Stream pdf, int page, System.Drawing.SizeF size)
    {
        var limit = size.Height > size.Width * 3
            ? Math.Min(StripWidth / size.Width, StripHeight / size.Height)
            : MaxSide / Math.Max(size.Width, size.Height);
        var scale = Math.Min(limit, MaxScale);
        if (!(scale > 0) || !(Math.Min(size.Width, size.Height) > 0))
            throw new InvalidOperationException($"A página {page + 1} não pôde ser lida.");
        using var bitmap = Conversion.ToImage(pdf, page, leaveOpen: true, options: new RenderOptions(
            Width: Math.Max(1, (int)MathF.Round(size.Width * scale)), Height: Math.Max(1, (int)MathF.Round(size.Height * scale)), BackgroundColor: SKColors.White));
        using var jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        return jpeg.ToArray();
    }

    private static T Open<T>(string path, Func<Stream, T> read)
    {
        try
        {
            using var pdf = File.OpenRead(path);
            return read(pdf);
        }
        catch (Exception e) when (e is PdfPasswordProtectedException or PdfUnsupportedSecuritySchemeException)
        {
            throw new InvalidOperationException("Este PDF tem senha. Salve uma cópia sem senha e importe de novo.", e);
        }
        catch (PdfException e)
        {
            throw new InvalidOperationException("Este PDF está corrompido ou não pôde ser lido.", e);
        }
    }
}
