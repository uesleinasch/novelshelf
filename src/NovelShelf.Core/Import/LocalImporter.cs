using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using NovelShelf.Core.Library;

namespace NovelShelf.Core.Import;

public sealed class LocalImporter(LibraryStore store, AppPaths paths)
{
    private const long MaxTextSize = 50 * 1024 * 1024;

    public string FolderFor(LibraryNovel work) => Path.Combine(paths.Locals, work.BookId);

    public (LibraryNovel Work, bool Added) Import(string path)
    {
        if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Por enquanto só dá para importar arquivos TXT, CBZ e PDF.");
        if (new FileInfo(path).Length > MaxTextSize)
            throw new InvalidOperationException("Este arquivo passa de 50 MB, grande demais para um livro de texto.");

        var content = File.ReadAllBytes(path);
        var key = Convert.ToHexStringLower(SHA256.HashData(content));
        LibraryNovel? existing;
        LibraryNovel work;
        try
        {
            existing = store.FindLocal(key);
            work = existing ?? store.AddLocalBook(TextFileReader.Read(Path.GetFileNameWithoutExtension(path), content), key);
        }
        catch (SqliteException e)
        {
            throw new InvalidOperationException($"Não foi possível gravar na biblioteca: {e.Message}", e);
        }
        try
        {
            Directory.CreateDirectory(FolderFor(work));
            File.WriteAllBytes(Path.Combine(FolderFor(work), $"{key}.txt"), content);
        }
        catch when (existing is null)
        {
            store.DeleteNovel(work.Id);
            Forget(work);
            throw;
        }
        return (work, existing is null);
    }

    public void Forget(LibraryNovel work)
    {
        if (Directory.Exists(FolderFor(work)))
            Directory.Delete(FolderFor(work), recursive: true);
    }
}
