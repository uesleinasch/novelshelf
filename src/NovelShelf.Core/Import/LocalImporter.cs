using System.Security.Cryptography;
using NovelShelf.Core.Library;

namespace NovelShelf.Core.Import;

public sealed class LocalImporter(LibraryStore store, AppPaths paths)
{
    private const long MaxTextSize = 50 * 1024 * 1024;

    public string FolderFor(long workId) => Path.Combine(paths.Locals, workId.ToString());

    public (LibraryNovel Work, bool Added) Import(string path)
    {
        if (!Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Por enquanto só dá para importar arquivos TXT.");
        if (new FileInfo(path).Length > MaxTextSize)
            throw new InvalidOperationException("Este arquivo passa de 50 MB, grande demais para um livro de texto.");

        var content = File.ReadAllBytes(path);
        var key = Convert.ToHexStringLower(SHA256.HashData(content));
        var existing = store.FindLocal(key);
        var work = existing ?? store.AddLocalBook(TextFileReader.Read(Path.GetFileNameWithoutExtension(path), content), key);
        try
        {
            Directory.CreateDirectory(FolderFor(work.Id));
            File.WriteAllBytes(Path.Combine(FolderFor(work.Id), $"{key}.txt"), content);
        }
        catch when (existing is null)
        {
            store.DeleteNovel(work.Id);
            Forget(work.Id);
            throw;
        }
        return (work, existing is null);
    }

    public void Forget(long workId)
    {
        if (Directory.Exists(FolderFor(workId)))
            Directory.Delete(FolderFor(workId), recursive: true);
    }
}
