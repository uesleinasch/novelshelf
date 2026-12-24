using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using NovelShelf.Comics;
using NovelShelf.Core.Comics;

namespace NovelShelf.Core.Import;

public sealed record ComicFileInfo(string Series, string Title, double Number, string? Author, bool RightToLeft);

internal sealed record ExtractedChapter(string Key, string Title, string Folder, int PageCount);

public static partial class ComicArchive
{
    private const int MaxEntries = 20_000;
    private const int MaxEntrySize = 100 * 1024 * 1024;
    private const long MaxTotalSize = 2L * 1024 * 1024 * 1024;
    private const long MaxPixels = 100_000_000;
    private const int MaxInfoSize = 1024 * 1024;

    // Os formatos que o Skia não lê também entram: a página dá erro em vez de sumir do livro sem aviso.
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp", ".avif", ".jxl", ".heic" };

    public static readonly IComparer<string> NaturalOrder = Comparer<string>.Create((a, b) =>
        CultureInfo.InvariantCulture.CompareInfo.Compare(a, b, CompareOptions.NumericOrdering | CompareOptions.IgnoreCase) is var order && order != 0
            ? order
            : string.CompareOrdinal(a, b));

    public static ComicFileInfo Inspect(string path) => Open(path, zip =>
    {
        var (series, title, number) = ParseName(path);
        var info = zip.Entries.FirstOrDefault(e => e.FullName.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase)) is { } entry
            ? ReadInfo(Read(entry, MaxInfoSize))
            : null;
        string? Field(string name) => info?.Element(name)?.Value.Trim() is { Length: > 0 } value ? value : null;
        number ??= ParseNumber(Field("Number")) ?? ParseNumber(Field("Volume"));
        return new ComicFileInfo(Field("Series") ?? series, title, number ?? 0, Field("Writer"),
            string.Equals(Field("Manga"), "YesAndRightToLeft", StringComparison.OrdinalIgnoreCase));
    });

    internal static IReadOnlyList<ExtractedChapter> Extract(string path, string title, string target, CancellationToken ct) => Open(path, zip =>
    {
        if (zip.Entries.Count > MaxEntries)
            throw new InvalidOperationException($"Este arquivo tem mais de {MaxEntries} itens.");
        var folders = zip.Entries
            .Select(e => (Entry: e, Path: e.FullName.Replace('\\', '/')))
            .Where(p => IsPage(p.Path))
            .GroupBy(p => p.Path[..(p.Path.LastIndexOf('/') + 1)].Trim('/'))
            .OrderBy(g => g.Key, NaturalOrder)
            .ToList();
        if (folders.Count == 0)
            throw new InvalidOperationException("Este arquivo não tem páginas.");

        var common = CommonFolders(folders.Select(f => f.Key.Split('/')).ToList());
        var total = 0L;
        var chapters = new List<ExtractedChapter>();
        foreach (var (index, folder) in folders.Index())
        {
            var output = Path.Combine(target, index.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(output);
            var count = 0;
            foreach (var (entry, name) in folder.OrderBy(p => p.Path, NaturalOrder))
            {
                ct.ThrowIfCancellationRequested();
                var bytes = Read(entry, (int)Math.Min(MaxEntrySize, MaxTotalSize - total));
                total += bytes.Length;
                var pixels = CoverImage.PixelCount(bytes);
                if (pixels == 0)
                    throw new InvalidOperationException($"A página '{name}' não pôde ser lida.");
                if (pixels > MaxPixels)
                    throw new InvalidOperationException($"A página '{name}' é grande demais.");
                File.WriteAllBytes(Path.Combine(output, $"{count++:D5}{ComicDownloader.Extension(bytes)}"), bytes);
            }
            var relative = string.Join(" - ", folder.Key.Split('/').Skip(common));
            chapters.Add(new ExtractedChapter(folder.Key, relative.Length == 0 ? title : $"{title} — {relative}", output, count));
        }
        return chapters;
    });

    private static bool IsPage(string path)
    {
        var segments = path.Split('/');
        return ImageExtensions.Contains(Path.GetExtension(path)) && segments[^1][0] != '.' && !segments.Contains("__MACOSX");
    }

    private static int CommonFolders(List<string[]> folders)
    {
        var common = 0;
        while (folders.All(f => f.Length > common && f[common] == folders[0][common]))
            common++;
        return common;
    }

    private static T Open<T>(string path, Func<ZipArchive, T> read)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return read(zip);
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException)
        {
            throw new InvalidOperationException("Este arquivo não é um CBZ válido.", e);
        }
    }

    // O tamanho declarado no zip pode mentir, por isso o limite vale para os bytes lidos.
    private static byte[] Read(ZipArchiveEntry entry, int limit)
    {
        using var input = entry.Open();
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            if (output.Length + read > limit)
                throw new InvalidOperationException($"'{entry.FullName}' passa do tamanho permitido.");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static XElement? ReadInfo(byte[] xml)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            return XDocument.Load(reader).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    internal static (string Series, string Title, double? Number) ParseName(string path)
    {
        var raw = Path.GetFileNameWithoutExtension(path);
        var title = Spaces().Replace(Tags().Replace(raw.Replace('_', ' '), " "), " ").Trim();
        if (title.Length == 0)
            title = raw;
        var match = Marked().Match(title);
        if (!match.Success)
            match = Trailing().Match(title);
        var series = (match.Success ? title[..match.Index] : title).Trim(' ', '-', '–', '—', ',', '#');
        if (series.Length == 0)
            series = Path.GetFileName(Path.GetDirectoryName(path)) is { Length: > 0 } folder ? folder : title;
        return (series, title, match.Success ? ParseNumber(match.Groups["n"].Value) : null);
    }

    private static double? ParseNumber(string? text) =>
        double.TryParse(text?.Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number) ? number : null;

    [GeneratedRegex(@"\[[^\]]*\]|\([^)]*\)|\{[^}]*\}")]
    private static partial Regex Tags();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:volume|vol|v|tomo|cap[íi]tulo|cap|chapter|ch|c|edi[çc][ãa]o|ed|n[ºo°]|#)\.?\s*(?<n>\d+(?:[.,]\d+)?)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Marked();

    [GeneratedRegex(@"(?<=\S)[\s\-–—]+(?<n>\d+(?:[.,]\d+)?)(?:\s+[-–—]\s.*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex Trailing();
}
