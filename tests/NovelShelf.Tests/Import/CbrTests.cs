using System.Text;
using NovelShelf.Comics;
using NovelShelf.Core.Books;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using SkiaSharp;

namespace NovelShelf.Tests.Import;

public sealed class CbrTests : IDisposable
{
    private static readonly byte[] Page = Image(60, 90);
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-cbr-").FullName;
    private readonly AppPaths _paths;
    private readonly LibraryStore _store;
    private readonly ComicDownloader _downloader;
    private readonly LocalComicImporter _importer;

    public CbrTests()
    {
        _paths = new AppPaths(Path.Combine(_dir, "dados"));
        _paths.EnsureCreated();
        _store = new LibraryStore(_paths.Database);
        _downloader = new ComicDownloader(_store, null!, _paths);
        _importer = new LocalComicImporter(_store, _paths, _downloader);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed record Item(string Name, byte[] Content, uint? DeclaredSize = null, bool Encrypted = false, bool Damaged = false, bool Continues = false);

    private static byte[] Image(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Gray);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // RAR sem compressão (método "store"), nos formatos 4 e 5: só o RAR proprietário cria os comprimidos.
    private string Rar(string name, int version, params Item[] items) => Rar(name, version, false, items);

    private string Rar(string name, int version, bool solid, params Item[] items)
    {
        var file = new MemoryStream();
        file.Write(version == 4 ? "Rar!\x1a\x07\0"u8 : "Rar!\x1a\x07\x01\0"u8);
        if (version == 4)
            Block4(file, 0x73, (ushort)(solid ? 8 : 0), new byte[6]);
        else
            Block5(file, [1, 0, (byte)(solid ? 4 : 0)]);
        foreach (var item in items)
        {
            var size = item.DeclaredSize ?? (uint)item.Content.Length;
            var crc = item.Damaged ? 0 : LocalComicImporterTests.Crc(item.Content);
            var path = Encoding.UTF8.GetBytes(item.Name);
            if (version == 4)
            {
                byte[] body = [.. BitConverter.GetBytes(item.Content.Length), .. BitConverter.GetBytes(size), 3, .. BitConverter.GetBytes(crc),
                    0, 0, 0x21, 0x50, 20, 0x30, .. BitConverter.GetBytes((ushort)path.Length), 0xA4, 0x81, 0, 0, .. path];
                Block4(file, 0x74, (ushort)(0x8000 | (item.Encrypted ? 4 : 0) | (item.Continues ? 2 : 0)), body);
            }
            else
            {
                Block5(file, [2, 2, .. Number((uint)item.Content.Length), 4, .. Number(size), 0, .. BitConverter.GetBytes(crc), 0, 1, .. Number((uint)path.Length), .. path]);
            }
            file.Write(item.Content);
        }
        if (version == 4)
            Block4(file, 0x7B, 0x4000, []);
        else
            Block5(file, [5, 0, 0]);
        var target = Path.Combine(_dir, name);
        File.WriteAllBytes(target, file.ToArray());
        return target;
    }

    private static void Block4(Stream file, byte type, ushort flags, byte[] body)
    {
        byte[] header = [type, .. BitConverter.GetBytes(flags), .. BitConverter.GetBytes((ushort)(body.Length + 7)), .. body];
        file.Write(BitConverter.GetBytes((ushort)LocalComicImporterTests.Crc(header)));
        file.Write(header);
    }

    private static void Block5(Stream file, byte[] body)
    {
        byte[] header = [.. Number((uint)body.Length), .. body];
        file.Write(BitConverter.GetBytes(LocalComicImporterTests.Crc(header)));
        file.Write(header);
    }

    private static byte[] Number(uint value)
    {
        var bytes = new List<byte>();
        for (; value > 127; value >>= 7)
            bytes.Add((byte)(value | 128));
        bytes.Add((byte)value);
        return [.. bytes];
    }

    private (LibraryNovel Work, ComicImport Result) Import(string path)
    {
        var file = _importer.Inspect(path);
        return _importer.Import(file, file.Info.Series, ct: TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(4, "Obra 1.cbr", false)]
    [InlineData(5, "Obra 1.cbr", false)]
    [InlineData(5, "Obra 1.cbz", false)]
    [InlineData(4, "Obra 1.cbr", true)]
    [InlineData(5, "Obra 1.cbr", true)]
    public void Rar_becomes_chapters_with_pages_in_natural_order_whatever_the_extension(int version, string name, bool solid)
    {
        var info = Encoding.UTF8.GetBytes("<ComicInfo><Series>Outra</Series><Number>7</Number><Writer>Autora</Writer></ComicInfo>");
        var path = Rar(name, version, solid, new("raiz/Cap 10/1.png", Page), new("raiz/Cap 2/pagina10.png", Image(10, 10)), new("leia.txt", [1, 2]),
            new("raiz/Cap 2/pagina2.png", Image(20, 20)), new("ComicInfo.xml", info));

        var work = Import(path).Work;

        Assert.Equal(("Outra", "Autora"), (work.Title, work.Author));
        var chapters = _store.GetComicChapters(work.Id);
        Assert.Equal(["Obra 1 — Cap 2", "Obra 1 — Cap 10"], chapters.Select(c => c.Title));
        Assert.Equal([400, 100], _downloader.PageFiles(work.Id, chapters[0]).Select(p => CoverImage.PixelCount(File.ReadAllBytes(p))));
        Assert.Equal(Page, File.ReadAllBytes(Assert.Single(_downloader.PageFiles(work.Id, chapters[1]))));
        Assert.Equal(ComicImport.AlreadyThere, Import(path).Result);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    public void Solid_rar_counts_the_items_it_only_skips(int version)
    {
        var path = Rar("Obra 1.cbr", version, true, new Item("lixo.bin", [1], DeclaredSize: 3_000_000_000), new Item("1.png", Page));

        Assert.Contains("passa do tamanho", Assert.Throws<InvalidOperationException>(() => Import(path)).Message);
        Assert.Empty(_store.GetNovels());
    }

    [Fact]
    public void Zip_named_cbr_is_read_as_zip_and_joins_the_same_series()
    {
        var first = Import(Rar("Obra 1.cbr", 5, new Item("1.png", Page))).Work;
        var path = Path.Combine(_dir, "Obra 2.cbr");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        using (var stream = zip.CreateEntry("1.png").Open())
            stream.Write(Page);

        Assert.Equal(first.Id, Import(path).Work.Id);
        Assert.Equal(2, _store.GetComicChapters(first.Id).Count);
    }

    [Theory]
    [InlineData(4, "../../fora.png")]
    [InlineData(5, "../../fora.png")]
    [InlineData(5, "/fora.png")]
    public void Entry_names_never_choose_where_files_go(int version, string name)
    {
        var work = Import(Rar("Obra 1.cbr", version, new Item(name, Page))).Work;

        Assert.False(File.Exists(Path.Combine(_dir, "fora.png")));
        Assert.Single(_downloader.PageFiles(work.Id, Assert.Single(_store.GetComicChapters(work.Id))));
    }

    [Theory]
    [InlineData(4, "senha", "senha")]
    [InlineData(4, "parte", "dividido")]
    [InlineData(4, "corrompida", "não é um CBZ nem um CBR válido")]
    [InlineData(5, "corrompida", "não é um CBZ nem um CBR válido")]
    [InlineData(4, "tamanho mentiroso", "passa do tamanho")]
    [InlineData(5, "tamanho mentiroso", "passa do tamanho")]
    [InlineData(5, "cortado", "não é um CBZ nem um CBR válido")]
    [InlineData(4, "sem páginas", "não tem páginas")]
    [InlineData(5, "só o começo", "não")]
    public void Bad_rar_gives_a_clear_error_and_leaves_nothing_behind(int version, string problem, string message)
    {
        var bad = problem switch
        {
            "senha" => new Item("2.png", Page, Encrypted: true),
            "parte" => new Item("2.png", Page, Continues: true),
            "corrompida" => new Item("2.png", Page, Damaged: true),
            "tamanho mentiroso" => new Item("2.png", Page, DeclaredSize: 2_000_000_000),
            "sem páginas" => new Item("leia.txt", [1]),
            _ => new Item("2.png", Page),
        };
        var path = problem == "sem páginas" ? Rar("Obra 1.cbr", version, bad) : Rar("Obra 1.cbr", version, new Item("1.png", Page), bad);
        if (problem is "cortado" or "só o começo")
            File.WriteAllBytes(path, File.ReadAllBytes(path)[..(problem == "cortado" ? ^40 : 8)]);

        var error = Assert.Throws<InvalidOperationException>(() => Import(path));

        Assert.Contains(message, error.Message);
        Assert.Empty(_store.GetNovels());
        Assert.Empty(Directory.GetDirectories(_paths.Comics));
    }
}
