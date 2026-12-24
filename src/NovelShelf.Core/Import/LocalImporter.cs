using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using NovelShelf.Core.Library;

namespace NovelShelf.Core.Import;

public sealed class LocalImporter(LibraryStore store, AppPaths paths)
{
    private const long MaxTextSize = 50 * 1024 * 1024;
    private const long MaxEpubSize = 500 * 1024 * 1024;

    public string FolderFor(LibraryNovel work) => Path.Combine(paths.Locals, work.BookId);

    public (LibraryNovel Work, bool Added, int SkippedImages) Import(string path)
    {
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is not (".txt" or ".epub"))
            throw new InvalidOperationException("Por enquanto só dá para importar arquivos TXT, EPUB, CBZ e PDF.");
        var limit = extension == ".txt" ? MaxTextSize : MaxEpubSize;
        if (new FileInfo(path).Length > limit)
            throw new InvalidOperationException($"Este arquivo passa de {limit / 1024 / 1024} MB, grande demais para um livro de texto.");

        using var original = File.OpenRead(path);
        var key = Convert.ToHexStringLower(SHA256.HashData(original));
        LibraryNovel? existing;
        LibraryNovel work;
        LocalBook? book = null;
        try
        {
            existing = store.FindLocal(key);
            if (existing is null)
            {
                var title = Path.GetFileNameWithoutExtension(path);
                book = extension == ".txt" ? TextFileReader.Read(title, File.ReadAllBytes(path)) : EpubReader.Read(title, path);
            }
            work = existing ?? store.AddLocalBook(book!, key);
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
                using var output = File.Create(copy);
                original.CopyTo(output);
            }
            if (book?.Cover is { } cover)
                new CoverCache(paths).Save(work.Id, null, cover);
        }
        catch when (existing is null)
        {
            store.DeleteNovel(work.Id);
            Forget(work);
            throw;
        }
        return (work, existing is null, book?.SkippedImages ?? 0);
    }

    public void Forget(LibraryNovel work)
    {
        if (Directory.Exists(FolderFor(work)))
            Directory.Delete(FolderFor(work), recursive: true);
    }
}
