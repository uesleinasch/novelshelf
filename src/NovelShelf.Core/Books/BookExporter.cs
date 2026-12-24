using System.Text;
using System.Text.RegularExpressions;
using NovelShelf.Comics;
using NovelShelf.Core.Html;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using NovelShelf.Core.Net;
using NovelShelf.Core.Sources;
using NovelShelf.Ebook;
using NovelShelf.Ebook.Epub;
using NovelShelf.Ebook.Mobi;

namespace NovelShelf.Core.Books;

public sealed record ExportedBook(
    string? EpubPath,
    string Azw3Path,
    string KindleFileName,
    string ThumbnailFileName,
    byte[]? CoverJpeg,
    int ChapterCount,
    int Volume = 0,
    int MissingImages = 0);

public sealed record VolumeExport(IReadOnlyList<ExportedBook> Books, IReadOnlyList<VolumeSpec> Plan, int TotalChapters)
{
    public int MissingImages => Books.Sum(b => b.MissingImages);
}

public sealed record CleanupPreview(int BuiltIn, IReadOnlyList<(string Rule, int Count)> Own);

public sealed partial class BookExporter(LibraryStore store, AppPaths paths, PoliteHttpClient http, SourceRegistry? sources = null)
{
    public async Task<ExportedBook> ExportAsync(long novelId, BookStyle? defaultStyle = null, CancellationToken ct = default)
    {
        var (novel, chapters) = Load(novelId);
        var whole = new VolumeSpec(0, 0, chapters.Count);
        return await BuildAsync(novel, chapters, whole, await GetCoverAsync(novel, ct), Style(novelId, defaultStyle), RulesFor(novel), ct);
    }

    public async Task<VolumeExport> ExportVolumesAsync(long novelId, BookStyle? defaultStyle = null,
        Func<IReadOnlyList<VolumeSpec>, IEnumerable<VolumeSpec>>? select = null, CancellationToken ct = default)
    {
        var (novel, chapters) = Load(novelId);
        var plan = Volumes.Split(chapters.Count, novel.VolumeSize);
        var cover = await GetCoverAsync(novel, ct);
        var style = Style(novelId, defaultStyle);
        var rules = RulesFor(novel);
        var books = new List<ExportedBook>();
        foreach (var volume in select?.Invoke(plan) ?? plan)
        {
            ct.ThrowIfCancellationRequested();
            books.Add(await BuildAsync(novel, chapters, volume, cover, style, rules, ct));
        }
        return new VolumeExport(books, plan, chapters.Count);
    }

    private (LibraryNovel Novel, IReadOnlyList<StoredChapter> Chapters) Load(long novelId)
    {
        var novel = store.GetNovel(novelId) ?? throw new KeyNotFoundException($"Novel {novelId} não está na biblioteca.");
        var chapters = store.GetChapters(novelId);
        if (chapters.Count == 0)
            throw new InvalidOperationException($"'{novel.Title}' ainda não tem capítulos baixados.");
        return (novel, chapters);
    }

    private BookStyle Style(long novelId, BookStyle? defaultStyle) =>
        store.GetBookStyle(novelId) ?? defaultStyle ?? BookStyle.Default;

    public string BuiltInRules(LibraryNovel novel) => sources?.All.FirstOrDefault(s => s.Id == novel.SourceId)?.CleanupRules ?? "";

    private CleanupRules RulesFor(LibraryNovel novel)
    {
        try
        {
            return CleanupRules.Parse($"{BuiltInRules(novel)}\n{store.GetCleanupRules(novel.Id)}");
        }
        catch (FormatException e)
        {
            throw new InvalidOperationException($"A limpeza de texto de '{novel.Title}' tem uma regra inválida. {e.Message}", e);
        }
    }

    public CleanupPreview PreviewCleanup(long novelId, string? ownRules, CancellationToken ct = default)
    {
        var (novel, chapters) = Load(novelId);
        var rules = CleanupRules.Parse($"{BuiltInRules(novel)}\n{ownRules}");
        var builtIn = CleanupRules.Parse(BuiltInRules(novel)).Rules.Count;
        var removed = new int[rules.Rules.Count];
        foreach (var chapter in chapters)
        {
            ct.ThrowIfCancellationRequested();
            ChapterHtmlSanitizer.Clean(chapter.Html, rules, removed);
        }
        return new CleanupPreview(removed.Take(builtIn).Sum(), rules.Rules.Zip(removed).Skip(builtIn).ToList());
    }

    private async Task<ExportedBook> BuildAsync(LibraryNovel novel, IReadOnlyList<StoredChapter> all, VolumeSpec volume, byte[]? cover, BookStyle style,
        CleanupRules rules, CancellationToken ct)
    {
        var chapters = await Task.Run(() => all.Skip(volume.First).Take(volume.Count)
            .Select(c => c with { Html = ChapterHtmlSanitizer.Clean(c.Html, rules) }).ToList(), ct);
        var key = Volumes.BookKey(novel.BookId, volume);
        cover = Volumes.CoverFor(cover, volume);
        var images = new Dictionary<string, BookImage>();
        var missing = new HashSet<string>();
        var content = new BookContent(
            Identifier: Volumes.Identifier(key),
            Title: Volumes.Title(novel.Title, volume),
            Author: novel.Author,
            Language: novel.Language ?? "pt-BR",
            Description: novel.Synopsis,
            Modified: chapters.Max(c => c.DownloadedAt),
            CoverJpeg: cover,
            Chapters: chapters.Select((c, i) => new BookChapter(style.ChapterTitle(volume.First + i + 1, c.Title),
                novel.IsLocal ? WithImages(novel, c.Html, images, missing) : c.Html)).ToList(),
            Style: style);
        content = content with { Images = images.Values.ToList() };

        var fileName = Volumes.FileName(FileNameFor(novel), volume);
        var azw3Path = Path.Combine(paths.Books, fileName);
        var epubPath = Path.ChangeExtension(azw3Path, ".epub");

        WriteAtomically(epubPath, s => EpubWriter.Write(content, s));
        var mobi = ToMobi(content, UniqueIdFor(key));
        WriteAtomically(azw3Path, mobi.Write);

        return new ExportedBook(epubPath, azw3Path, fileName, mobi.ThumbnailFileName, cover, chapters.Count, volume.Number, missing.Count);
    }

    private string WithImages(LibraryNovel novel, string html, Dictionary<string, BookImage> images, HashSet<string> missing) =>
        LocalImages.Replace(html, (name, alt) =>
        {
            if (!images.TryGetValue(name, out var image))
            {
                var file = Path.Combine(LocalImages.FolderFor(paths, novel), name);
                if (!File.Exists(file))
                {
                    missing.Add(name);
                    return alt.Length == 0 ? "[imagem]" : $"[imagem: {alt}]";
                }
                images[name] = image = new BookImage(name, File.ReadAllBytes(file));
            }
            return $"<img src=\"{image.Path}\" alt=\"{alt}\" />";
        });

    public static MobiBook ToMobi(BookContent content, uint uniqueId)
    {
        var images = content.Images ?? [];
        var uris = images.Index().ToDictionary(i => i.Item.Path, i => MobiBook.EmbedUri(i.Index));
        return new()
        {
            Title = content.Title,
            Authors = content.Author is null ? [] : [content.Author],
            Description = content.Description,
            Language = content.Language,
            CreatedDate = content.Modified,
            UniqueId = uniqueId,
            CoverImage = content.CoverJpeg,
            CssFlows = [content.Css],
            Images = images.Select(i => i.Jpeg).ToList(),
            Chapters = content.Chapters.Select(c => new MobiChapter(c.Title,
                ImageSource().Replace(content.ChapterBody(c), m => $"<img src=\"{uris[m.Groups[1].Value]}\""))).ToList(),
        };
    }

    [GeneratedRegex(@"<img src=""(img/[^""]+)""")]
    private static partial Regex ImageSource();

    public static uint UniqueIdFor(string bookId)
    {
        const uint offset = 2166136261, prime = 16777619;
        var hash = offset;
        foreach (var b in Encoding.UTF8.GetBytes(bookId))
            hash = (hash ^ b) * prime;
        return hash;
    }

    public static string FileNameFor(LibraryNovel novel) =>
        novel.Kind == WorkKind.Comic ? $"hq-{novel.Slug}" : $"{novel.SourceId}-{novel.Slug}";

    private async Task<byte[]?> GetCoverAsync(LibraryNovel novel, CancellationToken ct)
    {
        var cache = new CoverCache(paths);
        if (cache.TryReadOwn(novel.BookId) is { } own)
            return own;
        if (cache.TryRead(novel.Id, novel.CoverUrl) is { } cached)
            return cached;
        if (novel.CoverUrl is null)
            return null;

        try
        {
            var bytes = CoverImage.ToJpeg(await http.GetBytesAsync(novel.CoverUrl, ct));
            if (bytes is null)
                return null;
            cache.Save(novel.Id, novel.CoverUrl, bytes);
            return bytes;
        }
        catch (HttpRequestException)
        {
            return null;
        }
    }

    private static void WriteAtomically(string path, Action<Stream> write)
    {
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
            write(stream);
        File.Move(temp, path, overwrite: true);
    }
}
