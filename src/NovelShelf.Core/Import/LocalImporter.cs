using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using NovelShelf.Core.Library;

namespace NovelShelf.Core.Import;

public sealed class LocalImporter(LibraryStore store, AppPaths paths)
{
    private const long MaxTextSize = 50 * 1024 * 1024;
    private const long MaxEpubSize = 500 * 1024 * 1024;

    public string FolderFor(LibraryNovel work) => Path.Combine(paths.Locals, work.BookId);

    public (LibraryNovel Work, bool Added, int SkippedImages, int RestoredImages) Import(string path)
    {
        var extension = AcceptedExtension(path);
        using var original = File.OpenRead(path);
        var key = Convert.ToHexStringLower(SHA256.HashData(original));
        LibraryNovel? existing;
        LibraryNovel work;
        LocalBook? book = null;
        List<string> missing;
        var restored = 0;
        try
        {
            if (store.FindLocalComic(key) is { } comic)
                return (comic, false, 0, 0);
            existing = store.FindLocal(key);
            if (existing is null)
                book = ReadBook(path, extension);
            work = existing ?? store.AddLocalBook(book!, key);
            missing = store.GetChapters(work.Id).SelectMany(c => LocalImages.Names(c.Html)).Distinct()
                .Where(n => !File.Exists(Path.Combine(LocalImages.FolderFor(paths, work), n))).ToList();
        }
        catch (SqliteException e)
        {
            throw new InvalidOperationException($"Não foi possível gravar na biblioteca: {e.Message}", e);
        }
        try
        {
            Directory.CreateDirectory(FolderFor(work));
            var copy = Path.Combine(FolderFor(work), key + extension);
            if (!File.Exists(copy))
            {
                original.Position = 0;
                Write(copy, original);
            }
            if (missing.Count > 0)
            {
                book ??= extension == ".docx" ? DocxReader.Read(work.Title, path) : EpubReader.Read(work.Title, path);
                Directory.CreateDirectory(LocalImages.FolderFor(paths, work));
                foreach (var name in missing.Where(book.Images!.ContainsKey))
                {
                    Write(Path.Combine(LocalImages.FolderFor(paths, work), name), new MemoryStream(book.Images![name]));
                    restored++;
                }
                if (existing is not null && restored > 0)
                    store.MarkResendAll(work.Id);
            }
            if (existing is null && book!.Cover is { } cover)
                new CoverCache(paths).Save(work.Id, null, cover);
        }
        catch when (existing is null)
        {
            store.DeleteNovel(work.Id);
            Forget(work);
            throw;
        }
        return (work, existing is null, book?.SkippedImages ?? 0, existing is null ? 0 : restored);
    }

    public (LibraryNovel Work, bool Replaced, int SkippedImages) Replace(long workId, string path)
    {
        var extension = AcceptedExtension(path);
        using var original = File.OpenRead(path);
        var key = Convert.ToHexStringLower(SHA256.HashData(original));
        var added = new List<string>();
        LibraryNovel work;
        LocalBook book;
        try
        {
            if (store.GetNovel(workId) is not { IsLocal: true, Kind: WorkKind.Novel } current)
                throw new InvalidOperationException("Só dá para trocar o arquivo de um livro de texto importado do PC.");
            if (current.RemoteKey == key)
                return (current, false, 0);
            if ((store.FindLocal(key) ?? store.FindLocalComic(key)) is { } other)
                throw new InvalidOperationException($"{Path.GetFileName(path)} já está na biblioteca como outra obra: {other.Title}. Remova essa obra antes de usar o arquivo aqui.");
            book = ReadBook(path, extension);

            void Add(string file, Stream content)
            {
                if (File.Exists(file))
                    return;
                added.Add(file);
                Write(file, content);
            }
            Directory.CreateDirectory(LocalImages.FolderFor(paths, current));
            foreach (var (name, content) in book.Images ?? new Dictionary<string, byte[]>())
                Add(Path.Combine(LocalImages.FolderFor(paths, current), name), new MemoryStream(content));
            original.Position = 0;
            Add(Path.Combine(FolderFor(current), key + extension), original);
            work = store.ReplaceLocalContent(workId, book, key);
        }
        catch (Exception e)
        {
            foreach (var file in added)
                IgnoringDisk(() => File.Delete(file));
            if (e is SqliteException)
                throw new InvalidOperationException($"Não foi possível gravar na biblioteca: {e.Message}", e);
            throw;
        }

        // A troca já valeu: daqui em diante, um erro de disco só deixa sobra.
        var keep = (book.Images?.Keys ?? []).Append(key + extension).ToHashSet();
        IgnoringDisk(() =>
        {
            foreach (var file in Directory.EnumerateFiles(FolderFor(work), "*", SearchOption.AllDirectories).Where(f => !keep.Contains(Path.GetFileName(f))).ToList())
                IgnoringDisk(() => File.Delete(file));
        });
        var covers = new CoverCache(paths);
        if (book.Cover is { } cover && !File.Exists(covers.PathFor(work.Id)))
            IgnoringDisk(() => covers.Save(work.Id, null, cover));
        return (work, true, book.SkippedImages);
    }

    private static string AcceptedExtension(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".doc")
            throw new InvalidOperationException("O formato antigo do Word (.doc) não é aceito. Abra no Word, salve como DOCX e importe de novo.");
        if (extension is not (".txt" or ".epub" or ".pdf" or ".docx"))
            throw new InvalidOperationException("Por enquanto só dá para importar arquivos TXT, EPUB, DOCX, CBZ, CBR e PDF.");
        var limit = extension == ".txt" ? MaxTextSize : MaxEpubSize;
        if (new FileInfo(path).Length > limit)
            throw new InvalidOperationException($"Este arquivo passa de {limit / 1024 / 1024} MB, grande demais para um livro de texto.");
        return extension;
    }

    private static LocalBook ReadBook(string path, string extension)
    {
        var title = Path.GetFileNameWithoutExtension(path);
        return extension switch
        {
            ".txt" => TextFileReader.Read(title, File.ReadAllBytes(path)),
            ".pdf" => PdfTextReader.Read(title, path),
            ".docx" => DocxReader.Read(title, path),
            _ => EpubReader.Read(title, path),
        };
    }

    private static void Write(string file, Stream content)
    {
        try
        {
            using (var output = File.Create(file + ".tmp"))
                content.CopyTo(output);
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch
        {
            IgnoringDisk(() => File.Delete(file + ".tmp"));
            throw;
        }
    }

    private static void IgnoringDisk(Action action)
    {
        try
        {
            action();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    public void Forget(LibraryNovel work)
    {
        if (Directory.Exists(FolderFor(work)))
            Directory.Delete(FolderFor(work), recursive: true);
    }
}
