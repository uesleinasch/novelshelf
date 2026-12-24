using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using NovelShelf.Comics;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Library;

namespace NovelShelf.Core.Import;

public sealed record ComicFile(string Path, string Hash, ComicFileInfo Info, LibraryNovel? Work, bool LooksLikeText = false);

public enum ComicImport
{
    Added,
    PagesRestored,
    AlreadyThere,
}

public sealed class LocalComicImporter(LibraryStore store, AppPaths paths, ComicDownloader downloader)
{
    public static bool Accepts(string path) => IsPdf(path) || Path.GetExtension(path).Equals(".cbz", StringComparison.OrdinalIgnoreCase);

    public static bool IsPdf(string path) => Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase);

    public ComicFile Inspect(string path)
    {
        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        var info = IsPdf(path) ? PdfPages.Inspect(path) : ComicArchive.Inspect(path);
        var work = store.FindLocalComic(hash) ?? store.FindLocal(hash);
        return new ComicFile(path, hash, info, work, work is null && IsPdf(path) && PdfTextReader.LooksLikeText(path));
    }

    public static string SeriesKey(string series) =>
        "serie:" + string.Join(' ', series.Normalize(NormalizationForm.FormC).ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    public (LibraryNovel Work, ComicImport Result) Import(ComicFile file, string series, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (store.FindLocal(file.Hash) is { } text)
            return (text, ComicImport.AlreadyThere);
        var known = store.FindLocalComic(file.Hash);
        var missing = known is null
            ? null
            : store.GetComicChapters(known.Id)
                .Where(c => c.Key.StartsWith($"{file.Hash}/", StringComparison.Ordinal) && downloader.PageFiles(known.Id, c).Count < c.PageCount)
                .Select(c => c.Key).ToHashSet();
        if (missing is { Count: 0 })
            return (known!, ComicImport.AlreadyThere);

        var staging = Path.Combine(paths.Comics, "importando");
        DeleteFolder(staging);
        var placed = new List<string>();
        try
        {
            var chapters = (IsPdf(file.Path)
                    ? PdfPages.Extract(file.Path, file.Info.Title, staging, progress, ct)
                    : ComicArchive.Extract(file.Path, file.Info.Title, staging, ct))
                .Select(c => c with { Key = $"{file.Hash}/{c.Key}" }).ToList();
            if (known is not null)
            {
                Place(known.Id, chapters.Where(c => missing!.Contains(c.Key)), placed);
                return (known, ComicImport.PagesRestored);
            }

            var work = store.AddLocalComic(SeriesKey(series), series.Trim(), file.Info, chapters, id => Place(id, chapters, placed));
            placed.Clear();
            SaveCover(work.Id, chapters);
            return (work, ComicImport.Added);
        }
        catch (Exception e)
        {
            placed.ForEach(DeleteFolder);
            if (e is SqliteException)
                throw new InvalidOperationException($"Não foi possível gravar na biblioteca: {e.Message}", e);
            throw;
        }
        finally
        {
            DeleteFolder(staging);
        }
    }

    private void Place(long workId, IEnumerable<ExtractedChapter> chapters, List<string> placed)
    {
        Directory.CreateDirectory(downloader.ChapterRoot(workId));
        foreach (var chapter in chapters)
        {
            var target = Path.Combine(downloader.ChapterRoot(workId), ComicDownloader.FolderFor(chapter.Key));
            DeleteFolder(target);
            Directory.Move(chapter.Folder, target);
            placed.Add(target);
        }
    }

    private void SaveCover(long workId, List<ExtractedChapter> added)
    {
        var first = store.GetComicChapters(workId)[0];
        if (added.All(c => c.Key != first.Key))
            return;
        try
        {
            if (CoverImage.ToJpeg(File.ReadAllBytes(downloader.PageFiles(workId, first)[0])) is { } jpeg)
                new CoverCache(paths).Save(workId, null, jpeg);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void DeleteFolder(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}
