using System.IO.Compression;
using NovelShelf.Comics;
using NovelShelf.Core.Books;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using SkiaSharp;

namespace NovelShelf.Tests.Import;

public sealed class LocalComicImporterTests : IDisposable
{
    private static readonly byte[] Page = Image(60, 90);
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-cbz-").FullName;
    private readonly AppPaths _paths;
    private readonly LibraryStore _store;
    private readonly ComicDownloader _downloader;
    private readonly LocalComicImporter _importer;

    public LocalComicImporterTests()
    {
        _paths = new AppPaths(Path.Combine(_dir, "dados"));
        _paths.EnsureCreated();
        _store = new LibraryStore(_paths.Database);
        _downloader = new ComicDownloader(_store, null!, _paths);
        _importer = new LocalComicImporter(_store, _paths, _downloader);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static byte[] Image(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Gray);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private string Cbz(string name, params (string Name, byte[] Content)[] entries)
    {
        var path = Path.Combine(_dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        // O nome do arquivo entra no zip para que volumes iguais tenham hash diferente.
        foreach (var (entry, content) in entries.Append(("nome.txt", System.Text.Encoding.UTF8.GetBytes(name))))
        {
            using var stream = zip.CreateEntry(entry).Open();
            stream.Write(content);
        }
        return path;
    }

    private string Volume(string name) => Cbz(name, ("p1.png", Page));

    private (LibraryNovel Work, ComicImport Result) Import(string path, string? series = null)
    {
        var file = _importer.Inspect(path);
        return _importer.Import(file, series ?? file.Info.Series, ct: TestContext.Current.CancellationToken);
    }

    private string[] Titles(long id) => _store.GetComicChapters(id).Select(c => c.Title).ToArray();

    [Theory]
    [InlineData("Berserk v02.cbz", "Berserk", 2)]
    [InlineData("Berserk_Vol._10_(2019)_[Grupo].cbz", "Berserk", 10)]
    [InlineData("20th Century Boys 01.cbz", "20th Century Boys", 1)]
    [InlineData("Blade Runner 2049 - Edição 3.cbz", "Blade Runner 2049", 3)]
    [InlineData("Solo Capítulo 10.5 - A volta.cbz", "Solo", 10.5)]
    [InlineData("Saga 03 - O fim.cbz", "Saga", 3)]
    [InlineData("1984.cbz", "1984", 0)]
    public void Series_and_number_come_from_the_file_name(string name, string series, double number)
    {
        var info = ComicArchive.Inspect(Volume(name));

        Assert.Equal((series, number), (info.Series, info.Number));
    }

    [Fact]
    public void ComicInfo_wins_over_the_name_and_external_entities_are_ignored()
    {
        var secret = Path.Combine(_dir, "segredo.txt");
        File.WriteAllText(secret, "segredo");
        var good = Cbz("a 1.cbz", ("ComicInfo.xml", "<ComicInfo><Series>Série X</Series><Writer>Autora</Writer><Manga>YesAndRightToLeft</Manga></ComicInfo>"u8.ToArray()), ("1.png", Page));
        var hostile = Cbz("Outra 2.cbz", ("ComicInfo.xml", System.Text.Encoding.UTF8.GetBytes(
            $"<!DOCTYPE c [<!ENTITY x SYSTEM \"{new Uri(secret)}\">]><ComicInfo><Series>&x;</Series></ComicInfo>")), ("1.png", Page));

        var (work, _) = Import(good);

        Assert.Equal(("Série X", "Autora", true), (work.Title, work.Author, work.RightToLeft));
        Assert.DoesNotContain("segredo", ComicArchive.Inspect(hostile).Series);
    }

    [Fact]
    public async Task Volumes_of_a_series_make_one_work_in_natural_order()
    {
        var first = Import(Volume("Obra Vol 10.cbz")).Work;
        Import(Volume("Obra Vol 2.cbz"));
        var (last, _) = Import(Volume("Obra Vol 1.cbz"), "  obra ");

        Assert.Equal((first.Id, first.BookId, first.Slug, "Obra"), (last.Id, last.BookId, last.Slug, last.Title));
        Assert.Equal((WorkKind.Comic, 3, true), (last.Kind, last.DownloadedChapters, last.IsLocal));
        Assert.Equal(["Obra Vol 1", "Obra Vol 2", "Obra Vol 10"], Titles(last.Id));
        Assert.NotNull(new CoverCache(_paths).TryRead(last.Id, null));
        var book = await new ComicExporter(_store, _paths, _downloader).ExportAsync(last.Id, KindleProfile.Default, ct: TestContext.Current.CancellationToken);
        Assert.StartsWith("hq-obra-", book.KindleFileName);
    }

    [Fact]
    public void Folders_become_chapters_and_pages_keep_natural_order()
    {
        var path = Cbz("Obra 1.cbz", ("raiz/Cap 10/1.png", Page), ("raiz/Cap 2/pagina10.png", Image(10, 10)), ("raiz/Cap 2/pagina2.png", Image(20, 20)),
            ("__MACOSX/raiz/._1.png", [1]), ("raiz/Cap 2/.oculto.png", [1]));

        var work = Import(path).Work;

        Assert.Equal(["Obra 1 — Cap 2", "Obra 1 — Cap 10"], Titles(work.Id));
        var pages = _downloader.PageFiles(work.Id, _store.GetComicChapters(work.Id)[0]);
        Assert.Equal([400, 100], pages.Select(p => CoverImage.PixelCount(File.ReadAllBytes(p))));
    }

    [Fact]
    public void Same_file_is_not_duplicated_and_brings_missing_pages_back()
    {
        var path = Volume("Obra 1.cbz");
        var work = Import(path).Work;
        Assert.Equal(ComicImport.AlreadyThere, Import(path, "Outro nome").Result);

        Directory.Delete(_downloader.ChapterRoot(work.Id), recursive: true);
        _store.MarkSent(work.Id, 1);
        var (again, result) = Import(path, "Outro nome");

        Assert.Equal((ComicImport.PagesRestored, work.Id, false), (result, again.Id, _store.GetNovel(work.Id)!.ResendMarked));
        Assert.Single(_store.GetNovels());
        Assert.Single(_downloader.PageFiles(work.Id, Assert.Single(_store.GetComicChapters(work.Id))));
    }

    [Fact]
    public void Volume_in_the_middle_of_a_sent_work_resends_only_what_moved()
    {
        long id = 0;
        foreach (var number in new[] { 1, 2, 4, 5 })
            id = Import(Volume($"Obra {number}.cbz")).Work.Id;
        _store.SetVolumeSize(id, 2);
        _store.MarkSent(id, 4);

        Import(Volume("Obra 6.cbz"));
        Assert.False(_store.GetNovel(id)!.ResendMarked);

        var work = Import(Volume("Obra 3.cbz")).Work;
        var changed = Volumes.Changed(Volumes.Split(work.DownloadedChapters, work.VolumeSize), work.SentChapterCount, false, work.ResendRanges);
        Assert.Equal([2, 3], changed.Select(v => v.Number));
    }

    [Theory]
    [InlineData("página quebrada")]
    [InlineData("página gigante")]
    [InlineData("sem páginas")]
    [InlineData("não é zip")]
    public void Bad_file_leaves_nothing_behind(string problem)
    {
        var existing = Import(Volume("Obra 1.cbz")).Work;
        var path = problem switch
        {
            "página quebrada" => Cbz("Obra 2.cbz", ("1.png", Page), ("2.png", [1, 2, 3])),
            "página gigante" => Cbz("Obra 2.cbz", ("1.png", Page), ("2.png", Huge())),
            "sem páginas" => Cbz("Obra 2.cbz"),
            _ => Path.Combine(_dir, "Obra 2.cbz"),
        };
        if (problem == "não é zip")
            File.WriteAllText(path, "Rar!");

        Assert.Throws<InvalidOperationException>(() => Import(path));

        Assert.Single(_store.GetComicChapters(existing.Id));
        Assert.Equal([_downloader.ChapterRoot(existing.Id)], Directory.GetDirectories(_paths.Comics));
        Assert.Single(Directory.GetDirectories(_downloader.ChapterRoot(existing.Id)));
    }

    [Fact]
    public void Failure_to_place_the_pages_rolls_the_library_back()
    {
        File.WriteAllText(_downloader.ChapterRoot(1), "arquivo no lugar da pasta");

        Assert.ThrowsAny<IOException>(() => Import(Volume("Obra 1.cbz")));

        Assert.Empty(_store.GetNovels());
        Assert.Empty(Directory.GetDirectories(_paths.Comics));
    }

    [Fact]
    public void Failure_on_the_second_chapter_removes_the_first()
    {
        var file = Cbz("Obra 1.cbz", ("a/1.png", Page), ("b/1.png", Page));
        var work = Import(file).Work;
        var second = _store.GetComicChapters(work.Id)[1];
        _store.DeleteNovel(work.Id);
        Directory.Delete(_downloader.ChapterRoot(work.Id), recursive: true);
        Directory.CreateDirectory(_downloader.ChapterRoot(work.Id));
        File.WriteAllText(Path.Combine(_downloader.ChapterRoot(work.Id), second.Folder), "arquivo no lugar da pasta");

        Assert.ThrowsAny<IOException>(() => Import(file));

        Assert.Empty(_store.GetNovels());
        Assert.Empty(Directory.GetDirectories(_downloader.ChapterRoot(work.Id)));
    }

    [Fact]
    public void Entry_names_never_choose_where_files_go()
    {
        var work = Import(Cbz("Obra 1.cbz", ("../../fora.png", Page))).Work;

        Assert.False(File.Exists(Path.Combine(_dir, "fora.png")));
        Assert.Single(_downloader.PageFiles(work.Id, Assert.Single(_store.GetComicChapters(work.Id))));
    }

    [Fact]
    public async Task Missing_pages_of_a_local_work_ask_for_the_file()
    {
        var work = Import(Volume("Obra 1.cbz")).Work;
        Directory.Delete(_downloader.ChapterRoot(work.Id), recursive: true);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ComicExporter(_store, _paths, _downloader).ExportAsync(work.Id, KindleProfile.Default, ct: TestContext.Current.CancellationToken));

        Assert.Contains("Importe de novo", error.Message);
    }

    private static byte[] Huge()
    {
        var png = Image(1, 1);
        // Largura e altura no IHDR: 20000 x 20000, sem os pixels.
        byte[] size = [0, 0, 0x4E, 0x20, 0, 0, 0x4E, 0x20];
        size.CopyTo(png, 16);
        BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder((int)Crc(png.AsSpan(12, 17)))).CopyTo(png, 29);
        return png;
    }

    internal static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
                crc = (crc >> 1) ^ (0xEDB88320 & (uint)-(int)(crc & 1));
        }
        return ~crc;
    }
}
