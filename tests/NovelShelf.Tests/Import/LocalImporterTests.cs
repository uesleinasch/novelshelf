using NovelShelf.Core.Books;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using NovelShelf.Core.Net;

namespace NovelShelf.Tests.Import;

public sealed class LocalImporterTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-local-").FullName;
    private readonly AppPaths _paths;
    private readonly LibraryStore _store;
    private readonly LocalImporter _importer;
    private readonly string _file;

    public LocalImporterTests()
    {
        _paths = new AppPaths(Path.Combine(_dir, "dados"));
        _paths.EnsureCreated();
        _store = new LibraryStore(_paths.Database);
        _importer = new LocalImporter(_store, _paths);
        _file = Path.Combine(_dir, "Meu Livro.txt");
        File.WriteAllText(_file, "Capítulo 1\nUm\nCapítulo 2\nDois");
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Same_file_twice_is_one_work_even_when_renamed()
    {
        var (first, added, _, _) = _importer.Import(_file);
        var renamed = Path.Combine(_dir, "Outro nome.txt");
        File.Copy(_file, renamed);
        var (second, addedAgain, _, _) = _importer.Import(renamed);

        Assert.True(added);
        Assert.False(addedAgain);
        Assert.Equal((first.Id, first.BookId), (second.Id, second.BookId));
        Assert.True(first.IsLocal);
        Assert.Equal(("Meu Livro", 2, "Arquivos locais"), (first.Title, first.DownloadedChapters, first.SourceName));
        Assert.Single(_store.GetNovels());
        Assert.Empty(AutoSync.UpdateCandidates(_store.GetNovels(), includeComics: true));
    }

    [Fact]
    public async Task Exported_book_keeps_its_name_without_the_original()
    {
        var (work, _, _, _) = _importer.Import(_file);
        Assert.Single(Directory.GetFiles(_importer.FolderFor(work)));
        _importer.Forget(work);
        Assert.False(Directory.Exists(_importer.FolderFor(work)));
        using var http = new PoliteHttpClient(TimeSpan.Zero);
        var exporter = new BookExporter(_store, _paths, http);

        var first = await exporter.ExportAsync(work.Id, ct: TestContext.Current.CancellationToken);
        var second = await exporter.ExportAsync(work.Id, ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, first.ChapterCount);
        Assert.StartsWith("local-meu-livro-", first.KindleFileName);
        Assert.Equal((first.KindleFileName, first.ThumbnailFileName), (second.KindleFileName, second.ThumbnailFileName));
    }

    [Fact]
    public void Failure_to_keep_the_original_leaves_no_work_behind()
    {
        File.WriteAllText(_paths.Locals, "arquivo no lugar da pasta");

        Assert.ThrowsAny<IOException>(() => _importer.Import(_file));

        Assert.Empty(_store.GetNovels());
    }

    [Fact]
    public void Other_formats_are_refused()
    {
        var pdf = Path.Combine(_dir, "livro.pdf");
        File.WriteAllText(pdf, "%PDF");

        Assert.Throws<InvalidOperationException>(() => _importer.Import(pdf));
    }
}
