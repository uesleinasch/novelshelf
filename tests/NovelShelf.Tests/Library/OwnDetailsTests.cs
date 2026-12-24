using System.IO.Compression;
using System.Text;
using Microsoft.Data.Sqlite;
using NovelShelf.Comics;
using NovelShelf.Core.Books;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using NovelShelf.Core.Net;
using NovelShelf.Core.Sources;
using SkiaSharp;

namespace NovelShelf.Tests.Library;

public sealed class OwnDetailsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-own-").FullName;
    private readonly AppPaths _paths;
    private readonly LibraryStore _store;
    private readonly CoverCache _covers;

    public OwnDetailsTests()
    {
        _paths = Paths("dados");
        _store = new LibraryStore(_paths.Database);
        _covers = new CoverCache(_paths);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private AppPaths Paths(string name)
    {
        var paths = new AppPaths(Path.Combine(_dir, name));
        paths.EnsureCreated();
        return paths;
    }

    private static NovelDetails Details(string title, string? author) =>
        new("fake", "obra", new Uri("https://fake.test/obra"), title, author, null, null, [], null, 3, null);

    private LibraryNovel Novel(int chapters = 3)
    {
        var novel = _store.Upsert(Details("Da fonte", "Autor da fonte"));
        for (var i = 0; i < chapters; i++)
            _store.AddChapter(novel.Id, i, new ChapterPage(new Uri($"https://fake.test/{i}"), $"Cap {i + 1}", "<p>x</p>", null));
        return Reload(novel);
    }

    private LibraryNovel Reload(LibraryNovel novel) => _store.GetNovel(novel.Id)!;

    private static byte[] Image(int width, int height, SKEncodedImageFormat format = SKEncodedImageFormat.Png)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(format, 90);
        return data.ToArray();
    }

    private string ImageFile(string name, byte[] bytes)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    [Fact]
    public void Own_details_survive_a_source_update_and_blank_restores_the_source()
    {
        var novel = Novel();
        _store.SetOwnDetails(novel.Id, "  Meu\ntítulo ", "Meu autor");

        var updated = _store.Upsert(Details("Novo da fonte", "Novo autor"));
        Assert.Equal(("Meu título", "Meu autor"), (updated.Title, updated.Author));
        Assert.Equal(("Novo da fonte", "Novo autor"), (updated.SourceTitle, updated.SourceAuthor));
        Assert.Equal((novel.Slug, novel.BookId, BookExporter.FileNameFor(novel)), (updated.Slug, updated.BookId, BookExporter.FileNameFor(updated)));

        _store.SetOwnDetails(novel.Id, " ", null);
        Assert.Equal(("Novo da fonte", "Novo autor"), (Reload(novel).Title, Reload(novel).Author));
    }

    [Fact]
    public void Text_equal_to_the_source_keeps_following_it()
    {
        var novel = Novel();
        _store.SetOwnDetails(novel.Id, "Da fonte", "Autor da fonte");

        Assert.Equal("Novo", _store.Upsert(Details("Novo", null)).Title);
    }

    [Fact]
    public void Only_a_real_change_of_a_sent_work_asks_for_resend()
    {
        var novel = Novel();
        _store.SetOwnDetails(novel.Id, "Meu", null);
        Assert.False(Reload(novel).NeedsResend);

        _store.MarkSent(novel.Id, 3);
        _store.SetOwnDetails(novel.Id, "Meu", "Autor da fonte");
        Assert.False(Reload(novel).NeedsResend);
        _store.SetOwnDetails(novel.Id, "Meu", "Outro");
        Assert.True(Reload(novel).NeedsResend);
    }

    [Fact]
    public async Task Every_volume_carries_the_own_details_with_the_same_identity()
    {
        var ct = TestContext.Current.CancellationToken;
        var novel = Novel();
        _store.SetVolumeSize(novel.Id, 2);
        using var http = new PoliteHttpClient(TimeSpan.Zero);
        var exporter = new BookExporter(_store, _paths, http);
        var before = await exporter.ExportVolumesAsync(novel.Id, ct: ct);

        _store.SetOwnDetails(novel.Id, "Meu título", "Meu autor");
        var cover = CoverCache.ReadImage(ImageFile("capa.png", Image(300, 400)));
        _covers.SaveOwn(novel.BookId, cover);
        var after = await exporter.ExportVolumesAsync(novel.Id, ct: ct);

        Assert.Equal(before.Books.Select(b => (b.KindleFileName, b.ThumbnailFileName)), after.Books.Select(b => (b.KindleFileName, b.ThumbnailFileName)));
        foreach (var book in after.Books)
        {
            Assert.Equal(CoverImage.WithVolumeBadge(cover, book.Volume), book.CoverJpeg);
            var azw3 = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(book.Azw3Path, ct));
            Assert.Contains($"Meu título — Vol. 0{book.Volume}", azw3);
            Assert.Contains("Meu autor", azw3);
            using var epub = ZipFile.OpenRead(book.EpubPath!);
            using var opf = new StreamReader(epub.Entries.Single(e => e.Name.EndsWith(".opf", StringComparison.Ordinal)).Open());
            var package = await opf.ReadToEndAsync(ct);
            Assert.Contains("Meu título", package);
            Assert.Contains("Meu autor", package);
        }
    }

    [Fact]
    public void Own_cover_is_reduced_and_independent_from_the_source_cache()
    {
        var novel = Novel();
        var jpeg = CoverCache.ReadImage(ImageFile("grande.webp", Image(3000, 3000, SKEncodedImageFormat.Webp)));
        using (var decoded = SKBitmap.Decode(jpeg))
            Assert.Equal((1236, 1236), (decoded.Width, decoded.Height));
        _covers.SaveOwn(novel.BookId, jpeg);

        _covers.Save(novel.Id, null, [1]);
        _covers.Forget(novel.Id);
        Assert.Equal(jpeg, _covers.TryReadOwn(novel.BookId));

        _covers.ForgetOwn(novel.BookId);
        Assert.Null(_covers.TryReadOwn(novel.BookId));
        Assert.Empty(Directory.GetFiles(_paths.Covers));
    }

    [Fact]
    public void A_work_that_reuses_the_id_does_not_get_the_old_own_cover()
    {
        var removed = Novel();
        _covers.SaveOwn(removed.BookId, [1]);
        _store.DeleteNovel(removed.Id);

        var added = Novel();
        Assert.Equal(removed.Id, added.Id);
        Assert.False(_covers.HasOwn(added.BookId));
    }

    [Fact]
    public void Broken_image_is_refused_with_the_file_name()
    {
        var error = Assert.Throws<InvalidOperationException>(() => CoverCache.ReadImage(ImageFile("ruim.png", [1, 2, 3])));
        Assert.Contains("ruim.png", error.Message);
    }

    [Fact]
    public async Task Imported_comic_uses_own_title_and_cover_and_still_receives_its_series()
    {
        var ct = TestContext.Current.CancellationToken;
        var downloader = new ComicDownloader(_store, null!, _paths);
        var importer = new LocalComicImporter(_store, _paths, downloader);
        string Cbz(string name, int width)
        {
            var path = Path.Combine(_dir, name);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            using var entry = zip.CreateEntry("001.png").Open();
            entry.Write(Image(width, 90));
            return path;
        }
        var work = importer.Import(importer.Inspect(Cbz("Série 01.cbz", 60)), "Série", ct: ct).Work;
        _store.SetOwnDetails(work.Id, "Meu quadrinho", "Meu autor");
        _covers.SaveOwn(work.BookId, Image(200, 300, SKEncodedImageFormat.Jpeg));

        var again = importer.Import(importer.Inspect(Cbz("Série 02.cbz", 70)), "Série", ct: ct).Work;
        var book = await new ComicExporter(_store, _paths, downloader).ExportAsync(work.Id, KindleProfile.Default, ct: ct);

        Assert.Equal((work.Id, "Meu quadrinho", 2), (again.Id, again.Title, again.DownloadedChapters));
        Assert.Equal($"hq-{work.Slug}.azw3", book.KindleFileName);
        Assert.Equal(ComicPageProcessor.ProcessCover(_covers.TryReadOwn(work.BookId)!, KindleProfile.Default), book.CoverJpeg);
        Assert.Contains("Meu quadrinho", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(book.Azw3Path, ct)));
    }

    [Fact]
    public void Replacing_the_file_of_a_local_book_keeps_the_own_details()
    {
        var importer = new LocalImporter(_store, _paths);
        string Text(string name, string text)
        {
            var path = Path.Combine(_dir, name);
            File.WriteAllText(path, text);
            return path;
        }
        var work = importer.Import(Text("a.txt", "Capítulo 1\nUm")).Work;
        _store.SetOwnDetails(work.Id, "Meu livro", "Meu autor");
        _covers.SaveOwn(work.BookId, [1]);

        var after = importer.Replace(work.Id, Text("b.txt", "Capítulo 1\nOutro")).Work;

        Assert.Equal(("Meu livro", "Meu autor", "a"), (after.Title, after.Author, after.SourceTitle));
        Assert.Equal([1], _covers.TryReadOwn(after.BookId));
    }

    [Fact]
    public void Backup_carries_the_own_details_and_cover()
    {
        var novel = Novel();
        _store.SetOwnDetails(novel.Id, "Meu título", null);
        _covers.SaveOwn(novel.BookId, [1, 2]);
        var zip = Path.Combine(_dir, "b.zip");
        new LibraryBackup(_paths).Export(zip);

        var target = Paths("outro");
        var backup = new LibraryBackup(target);
        backup.PrepareRestore(zip);
        backup.ApplyPendingRestore();

        var restored = Assert.Single(new LibraryStore(target.Database).GetNovels());
        Assert.Equal(("Meu título", "Da fonte"), (restored.Title, restored.SourceTitle));
        Assert.Equal([1, 2], new CoverCache(target).TryReadOwn(restored.BookId));
    }

    [Fact]
    public void Library_from_schema_10_keeps_its_titles()
    {
        var novel = Novel();
        using (var db = new SqliteConnection($"Data Source={_paths.Database};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = "ALTER TABLE novels DROP COLUMN own_title; ALTER TABLE novels DROP COLUMN own_author; PRAGMA user_version = 10;";
            cmd.ExecuteNonQuery();
        }

        var upgraded = new LibraryStore(_paths.Database).GetNovel(novel.Id)!;

        Assert.Equal(("Da fonte", "Autor da fonte", "Da fonte"), (upgraded.Title, upgraded.Author, upgraded.SourceTitle));
    }
}
