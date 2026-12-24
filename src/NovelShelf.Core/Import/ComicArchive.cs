using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using NovelShelf.Comics;
using NovelShelf.Core.Comics;

namespace NovelShelf.Core.Import;

public sealed record ComicFileInfo(string Series, string Title, double Number, string? Author, bool RightToLeft);

internal sealed record ExtractedChapter(string Key, string Title, string Folder, int PageCount);

public static partial class ComicArchive
{
    private const string NotAComic = "Este arquivo não é um CBZ nem um CBR válido.";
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

    public static ComicFileInfo Inspect(string path)
    {
        var (series, title, number) = ParseName(path);
        XElement? info = null;
        Walk(path, (_, name, read) =>
        {
            if (!name.Equals("ComicInfo.xml", StringComparison.OrdinalIgnoreCase))
                return true;
            info = SafeZip.ReadXml(read(MaxInfoSize));
            return false;
        });
        string? Field(string name) => info?.Element(name)?.Value.Trim() is { Length: > 0 } value ? value : null;
        number ??= ParseNumber(Field("Number")) ?? ParseNumber(Field("Volume"));
        return new ComicFileInfo(Field("Series") ?? series, title, number ?? 0, Field("Writer"),
            string.Equals(Field("Manga"), "YesAndRightToLeft", StringComparison.OrdinalIgnoreCase));
    }

    // Um RAR sólido só pode ser lido na ordem em que foi gravado: primeiro os nomes decidem o lugar de cada página, depois as páginas são lidas.
    internal static IReadOnlyList<ExtractedChapter> Extract(string path, string title, string target, CancellationToken ct)
    {
        var pages = new List<(int Index, string Path)>();
        Walk(path, (index, name, _) =>
        {
            ct.ThrowIfCancellationRequested();
            if (index >= MaxEntries)
                throw new InvalidOperationException($"Este arquivo tem mais de {MaxEntries} itens.");
            if (IsPage(name))
                pages.Add((index, name));
            return true;
        });
        var folders = pages
            .GroupBy(p => p.Path[..(p.Path.LastIndexOf('/') + 1)].Trim('/'))
            .OrderBy(g => g.Key, NaturalOrder)
            .ToList();
        if (folders.Count == 0)
            throw new InvalidOperationException("Este arquivo não tem páginas.");

        var common = CommonFolders(folders.Select(f => f.Key.Split('/')).ToList());
        var places = new Dictionary<int, string>();
        var chapters = new List<ExtractedChapter>();
        foreach (var (index, folder) in folders.Index())
        {
            var output = Path.Combine(target, index.ToString(CultureInfo.InvariantCulture));
            Directory.CreateDirectory(output);
            foreach (var (number, page) in folder.OrderBy(p => p.Path, NaturalOrder).Index())
                places[page.Index] = Path.Combine(output, $"{number:D5}");
            var relative = string.Join(" - ", folder.Key.Split('/').Skip(common));
            chapters.Add(new ExtractedChapter(folder.Key, relative.Length == 0 ? title : $"{title} — {relative}", output, folder.Count()));
        }

        var total = 0L;
        Walk(path, (index, name, read) =>
        {
            ct.ThrowIfCancellationRequested();
            if (!places.Remove(index, out var place))
                return true;
            var bytes = read((int)Math.Min(MaxEntrySize, MaxTotalSize - total));
            total += bytes.Length;
            var pixels = CoverImage.PixelCount(bytes);
            if (pixels == 0)
                throw new InvalidOperationException($"A página '{name}' não pôde ser lida.");
            if (pixels > MaxPixels)
                throw new InvalidOperationException($"A página '{name}' é grande demais.");
            File.WriteAllBytes(place + ComicDownloader.Extension(bytes), bytes);
            return places.Count > 0;
        });
        return chapters;
    }

    // O começo do arquivo decide o tipo: há .cbr que é zip e .cbz que é rar.
    private static void Walk(string path, ArchiveVisitor visit)
    {
        if (SafeRar.IsRar(path))
        {
            SafeRar.Walk(path, NotAComic, MaxTotalSize, visit);
            return;
        }
        SafeZip.Open(path, NotAComic, zip =>
            zip.Entries.Index().All(e => visit(e.Index, e.Item.FullName.Replace('\\', '/'), limit => SafeZip.Read(e.Item, limit))));
    }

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
