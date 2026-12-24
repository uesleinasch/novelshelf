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
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension == ".doc")
            throw new InvalidOperationException("O formato antigo do Word (.doc) não é aceito. Abra no Word, salve como DOCX e importe de novo.");
        if (extension is not (".txt" or ".epub" or ".pdf" or ".docx"))
            throw new InvalidOperationException("Por enquanto só dá para importar arquivos TXT, EPUB, DOCX, CBZ, CBR e PDF.");
        var limit = extension == ".txt" ? MaxTextSize : MaxEpubSize;
        if (new FileInfo(path).Length > limit)
            throw new InvalidOperationException($"Este arquivo passa de {limit / 1024 / 1024} MB, grande demais para um livro de texto.");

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
            {
                var title = Path.GetFileNameWithoutExtension(path);
                book = extension switch
                {
                    ".txt" => TextFileReader.Read(title, File.ReadAllBytes(path)),
                    ".pdf" => PdfTextReader.Read(title, path),
                    ".docx" => DocxReader.Read(title, path),
                    _ => EpubReader.Read(title, path),
                };
            }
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
                using var output = File.Create(copy);
                original.CopyTo(output);
            }
            if (missing.Count > 0)
            {
                book ??= extension == ".docx" ? DocxReader.Read(work.Title, path) : EpubReader.Read(work.Title, path);
                Directory.CreateDirectory(LocalImages.FolderFor(paths, work));
                foreach (var name in missing.Where(book.Images!.ContainsKey))
                {
                    var file = Path.Combine(LocalImages.FolderFor(paths, work), name);
                    File.WriteAllBytes(file + ".tmp", book.Images![name]);
                    File.Move(file + ".tmp", file, overwrite: true);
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

    public void Forget(LibraryNovel work)
    {
        if (Directory.Exists(FolderFor(work)))
            Directory.Delete(FolderFor(work), recursive: true);
    }
}
