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

    private string Corrected(string name = "Meu Livro v2.txt", string text = "Capítulo 1\nUm certo")
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    private string[] FilesOf(LibraryNovel work) => Directory.GetFiles(_importer.FolderFor(work), "*", SearchOption.AllDirectories);

    [Fact]
    public void Replaced_file_keeps_the_work_and_marks_it_for_resend()
    {
        var work = _importer.Import(_file).Work;
        var original = Assert.Single(FilesOf(work));
        _store.SetVolumeSize(work.Id, 1);
        _store.MarkSent(work.Id, 2);
        _store.MarkResend(work.Id, [new ChapterRange(0, 1)]);

        var (after, replaced, _) = _importer.Replace(work.Id, Corrected());

        Assert.True(replaced);
        Assert.Equal((work.Id, work.BookId, work.Slug, "Meu Livro", 1, 1), (after.Id, after.BookId, after.Slug, after.Title, after.VolumeSize, after.DownloadedChapters));
        Assert.Equal(BookExporter.FileNameFor(work), BookExporter.FileNameFor(after));
        Assert.Equal((true, false, 2), (after.NeedsResend, after.ResendMarked, after.SentChapterCount));
        Assert.Equal("<p>Um certo</p>", Assert.Single(_store.GetChapters(work.Id)).Html);
        Assert.NotEqual(original, Assert.Single(FilesOf(work)));
    }

    [Fact]
    public void After_a_replacement_the_new_file_is_the_work_and_the_old_one_is_another()
    {
        var work = _importer.Import(_file).Work;
        Assert.False(_importer.Replace(work.Id, Corrected()).Work.NeedsResend);

        var again = _importer.Import(Corrected());
        var old = _importer.Import(_file);

        Assert.Equal((work.Id, false), (again.Work.Id, again.Added));
        Assert.True(old.Added);
        Assert.NotEqual((work.Id, work.Slug, work.BookId), (old.Work.Id, old.Work.Slug, old.Work.BookId));
        Assert.Equal(2, old.Work.DownloadedChapters);
    }

    [Fact]
    public void Same_file_changes_nothing_and_a_file_of_another_work_is_refused()
    {
        var work = _importer.Import(_file).Work;
        var other = _importer.Import(Corrected()).Work;
        _store.MarkSent(work.Id, 2);

        Assert.False(_importer.Replace(work.Id, _file).Replaced);
        Assert.Contains(other.Title, Assert.Throws<InvalidOperationException>(() => _importer.Replace(work.Id, Corrected())).Message);

        var after = _store.GetNovel(work.Id)!;
        Assert.Equal((false, 2), (after.NeedsResend, after.DownloadedChapters));
        Assert.Single(FilesOf(work));
        Assert.Single(FilesOf(other));
    }

    [Theory]
    [InlineData("arquivo ruim")]
    [InlineData("disco")]
    [InlineData("banco")]
    public void Failed_replacement_leaves_the_old_book_whole(string problem)
    {
        var work = _importer.Import(_file).Work;
        var before = FilesOf(work);
        var path = problem == "arquivo ruim" ? Corrected("novo.epub", "não é zip") : Corrected();
        if (problem == "disco")
            File.WriteAllText(Path.Combine(_importer.FolderFor(work), "img"), "arquivo no lugar da pasta");
        if (problem == "banco")
        {
            using var db = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_paths.Database};Pooling=False");
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "CREATE TRIGGER falha BEFORE UPDATE ON novels BEGIN SELECT RAISE(ABORT, 'falha'); END";
            cmd.ExecuteNonQuery();
        }

        Assert.True(Record.Exception(() => _importer.Replace(work.Id, path)) is InvalidOperationException or IOException);

        Assert.Equal((work.RemoteKey, 2), (_store.GetNovel(work.Id)!.RemoteKey, _store.GetChapters(work.Id).Count));
        Assert.Equal(before, FilesOf(work).Where(f => Path.GetFileName(f) != "img"));
    }

    [Fact]
    public void Other_formats_are_refused()
    {
        var pdf = Path.Combine(_dir, "livro.pdf");
        File.WriteAllText(pdf, "%PDF");

        Assert.Throws<InvalidOperationException>(() => _importer.Import(pdf));
    }
}
