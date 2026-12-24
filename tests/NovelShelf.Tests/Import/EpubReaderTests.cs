using System.IO.Compression;
using System.Xml.Linq;
using NovelShelf.Core.Books;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using NovelShelf.Core.Net;
using NovelShelf.Ebook;
using NovelShelf.Ebook.Epub;
using SkiaSharp;

namespace NovelShelf.Tests.Import;

public sealed class EpubReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-epub-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static readonly byte[] Picture = CreatePicture();

    private static byte[] CreatePicture()
    {
        using var bitmap = new SKBitmap(20, 30);
        bitmap.Erase(SKColors.Red);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private string Epub(string opf, params (string Name, object Content)[] files)
    {
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.epub");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in files.Append(("OPS/livro.opf", opf)).Append(("META-INF/container.xml",
            """<container xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OPS/livro.opf"/></rootfiles></container>""")))
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(content as byte[] ?? System.Text.Encoding.UTF8.GetBytes((string)content));
        }
        return path;
    }

    private static string Opf(string manifest, string spine, string meta = "", string toc = "") => $"""
        <package xmlns="http://www.idpf.org/2007/opf"><metadata xmlns:dc="http://purl.org/dc/elements/1.1/"><dc:title>Livro</dc:title>{meta}</metadata>
        <manifest>{manifest}</manifest><spine {toc}>{spine}</spine></package>
        """;

    private static string Item(string id, string href, string type = "application/xhtml+xml", string extra = "") =>
        $"""<item id="{id}" href="{href}" media-type="{type}" {extra}/>""";

    private static string Page(string body, string head = "<title/>") =>
        $"""<?xml version="1.0"?><html xmlns="http://www.w3.org/1999/xhtml"><head>{head}</head><body>{body}</body></html>""";

    private LocalBook ReadPage(string body, string head = "<title/>") => EpubReader.Read("arquivo",
        Epub(Opf(Item("a", "a.xhtml"), """<itemref idref="a"/>"""), ("OPS/a.xhtml", Page(body, head))));

    [Fact]
    public void Epub_written_by_the_app_comes_back_the_same()
    {
        BookChapter[] chapters = [new("Capítulo 1: Início & fim", "<p>Olá <em>mundo</em> &lt;3</p>\n<p>Dois</p>"), new("Capítulo 2", "<blockquote><p>Citação</p>\n</blockquote>\n<p>Fim</p>")];
        var path = Path.Combine(_dir, "volta.epub");
        using (var stream = File.Create(path))
            EpubWriter.Write(new BookContent("urn:uuid:1", "Meu <Livro>", "Autora", "en-US", "Sinopse & tal", DateTimeOffset.UnixEpoch.AddYears(20),
                NovelShelf.Comics.CoverImage.ToJpeg(Picture), chapters), stream);

        var book = EpubReader.Read("arquivo", path);

        Assert.Equal(("Meu <Livro>", "Autora", "Sinopse & tal", "en-US", 0), (book.Title, book.Author, book.Synopsis, book.Language, book.SkippedImages));
        Assert.NotNull(book.Cover);
        Assert.Equal(chapters.Select(c => (c.Title, c.XhtmlBody)), book.Chapters.Select(c => (c.Title, c.Html)));
    }

    private static string LocalImageTag(LocalBook book) => $"<img src=\"local:{Assert.Single(book.Images!).Key}\" alt=\"\" />";

    [Fact]
    public void Epub2_toc_joins_split_files_and_splits_anchored_chapters()
    {
        var ncx = """
            <?xml version="1.0"?><!DOCTYPE ncx PUBLIC "-//NISO//DTD ncx 2005-1//EN" "http://127.0.0.1:1/ncx.dtd">
            <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/"><navMap>
            <navPoint><navLabel><text>Um</text></navLabel><content src="../Texto/cap%201.xhtml"/>
              <navPoint><navLabel><text>Dois</text></navLabel><content src="../Texto/resto.xhtml#c2"/></navPoint></navPoint>
            <navPoint><navLabel><text>Três</text></navLabel><content src="../Texto/resto.xhtml#c3"/></navPoint>
            <navPoint><navLabel><text>Quatro</text></navLabel><content src="../Texto/figura.xhtml"/></navPoint>
            </navMap></ncx>
            """;
        var opf = Opf(
            Item("t", "Texto/titulo.xhtml") + Item("a", "Texto/cap%201.xhtml") + Item("b", "Texto/resto.xhtml") + Item("f", "Texto/figura.xhtml")
                + Item("d", "Texto/depois.xhtml") + Item("v", "Texto/vazio.xhtml") + Item("n", "toc/toc.ncx", "application/x-dtbncx+xml")
                + Item("c", "Imagens/c.png", "image/png"),
            """<itemref idref="t"/><itemref idref="a"/><itemref idref="b"/><itemref idref="f"/><itemref idref="v"/><itemref idref="d"/>""",
            """<dc:language>es</dc:language><meta name="cover" content="c"/>""", "toc=\"n\"");
        var book = EpubReader.Read("arquivo", Epub(opf,
            ("OPS/toc/toc.ncx", ncx), ("OPS/Imagens/c.png", Picture),
            ("OPS/Texto/titulo.xhtml", Page("<p>Dedicatória</p>")),
            ("OPS/Texto/cap 1.xhtml", Page("<h2>UM</h2><p>a</p>")),
            ("OPS/Texto/resto.xhtml", Page("<div><p>ainda um</p><div><h2 id=\"c2\">Dois</h2><p>b</p></div><blockquote><p><a id=\"c3\"/>c</p></blockquote></div>")),
            ("OPS/Texto/figura.xhtml", Page("<img src=\"../Imagens/x.png\"/><img src=\"../Imagens/c.png\"/>")),
            ("OPS/Texto/vazio.xhtml", Page(" ")),
            ("OPS/Texto/depois.xhtml", Page("<p>d</p>"))));

        Assert.Equal(
            [("Início", "<p>Dedicatória</p>"), ("Um", "<p>a</p>\n<p>ainda um</p>"), ("Dois", "<p>b</p>"), ("Três", "<blockquote><p>c</p>\n</blockquote>"), ("Quatro", $"<p>{LocalImageTag(book)}</p>\n<p>d</p>")],
            book.Chapters.Select(c => (c.Title, c.Html)));
        Assert.Equal(("es", 1), (book.Language, book.SkippedImages));
        Assert.NotNull(book.Cover);
    }

    [Fact]
    public void Notes_tables_and_div_paragraphs_keep_their_text_apart()
    {
        var html = Assert.Single(ReadPage(
            "<div>um</div><div>dois<br/>três</div><aside epub:type=\"footnote\" id=\"n\">nota</aside><i/>solto <b>texto</b><script/>"
            + "<table><tr><th>Nome</th><th>Idade</th></tr><tr><td><p>Ana</p></td><td>30<br/>anos</td></tr></table>"
            + "<table><tr><td><p>x</p><p>y</p></td></tr></table>",
            "<title/><style/><script src=\"a.js\"/>").Chapters).Html;

        Assert.Equal(["um", "doistrês", "nota", "solto texto", "Nome | Idade", "Ana | 30 anos", "x", "y"],
            XDocument.Parse($"<r>{html}</r>").Root!.Elements().Select(e => e.Value.Trim()));
        Assert.Contains("<i></i>solto", html);
    }

    [Theory]
    [InlineData("<h2 id=\"c1\">Um</h2><p>a</p><h2 id=\"c2\">Dois</h2><p>b</p>", "<p>a</p>", "<p>b</p>")]
    [InlineData("<h2><a name=\"c1\"></a>Um</h2><p>a</p><h2><a name=\"c2\"></a>Dois</h2><p>b</p>", "<p>a</p>", "<p>b</p>")]
    [InlineData("<blockquote><div><h2 id=\"c1\">Um</h2><p>a</p><h2 id=\"c2\">Dois</h2><p>b</p></div><p>c</p></blockquote>",
        "<blockquote><h2>Um</h2>\n<p>a</p>\n</blockquote>", "<blockquote><h2>Dois</h2>\n<p>b</p>\n<p>c</p>\n</blockquote>")]
    [InlineData("<table><tr><td id=\"c1\">a</td></tr><tr><td id=\"c2\">b</td></tr></table>", "<p>a</p>", "<p>b</p>")]
    public void Chapters_anchored_in_one_file_are_split_when_there_is_a_title_page(string body, string first, string second)
    {
        var book = EpubReader.Read("arquivo", Epub(
            Opf(Item("t", "t.xhtml") + Item("a", "a.xhtml") + Item("nav", "nav.xhtml", extra: "properties=\"nav\""), """<itemref idref="t"/><itemref idref="a"/>"""),
            ("OPS/nav.xhtml", Page("<nav epub:type=\"toc\"><ol><li><a href=\"a.xhtml#c1\">Um</a></li><li><a href=\"a.xhtml#c2\">Dois</a></li></ol></nav>")),
            ("OPS/t.xhtml", Page("<p>Rosto</p>")), ("OPS/a.xhtml", Page(body))));

        Assert.Equal([("Início", "<p>Rosto</p>"), ("Um", first), ("Dois", second)],
            book.Chapters.Select(c => (c.Title, c.Html.Replace("<a></a>", ""))));
    }

    [Fact]
    public void Books_without_a_useful_toc_use_one_chapter_per_file()
    {
        var book = EpubReader.Read("arquivo", Epub(
            Opf(Item("a", "a.xhtml") + Item("b", "b.xhtml") + Item("nav", "nav.xhtml", extra: "properties=\"nav\""),
                """<itemref idref="nav"/><itemref idref="a"/><itemref idref="b"/>""", "<dc:language>\"/&gt;</dc:language>"),
            ("OPS/nav.xhtml", Page("<h1>Sumário</h1><nav epub:type=\"toc\"><ol><li><a href=\"a.xhtml\">Começar</a></li></ol></nav>")),
            ("OPS/a.xhtml", Page("<h1>Abertura</h1><p>a</p>")), ("OPS/b.xhtml", Page("<p>b</p>"))));

        Assert.Equal([("Abertura", "<p>a</p>"), ("Parte 2", "<p>b</p>")], book.Chapters.Select(c => (c.Title, c.Html)));
        Assert.Null(book.Language);
    }

    [Theory]
    [InlineData("http://www.idpf.org/2008/embedding", false)]
    [InlineData("http://www.w3.org/2001/04/xmlenc#aes128-cbc", true)]
    public void Only_real_drm_is_refused(string algorithm, bool refused)
    {
        var path = Epub(Opf(Item("a", "a.xhtml"), """<itemref idref="a"/>"""), ("OPS/a.xhtml", Page("<p>a</p>")), ("META-INF/encryption.xml",
            $"""<encryption xmlns:e="http://www.w3.org/2001/04/xmlenc#"><e:EncryptedData><e:EncryptionMethod Algorithm="{algorithm}"/></e:EncryptedData></encryption>"""));

        if (refused)
            Assert.Contains("DRM", Assert.Throws<InvalidOperationException>(() => EpubReader.Read("arquivo", path)).Message);
        else
            Assert.Single(EpubReader.Read("arquivo", path).Chapters);
    }

    [Fact]
    public void Broken_empty_or_hostile_files_say_why()
    {
        var fake = Path.Combine(_dir, "ruim.epub");
        File.WriteAllText(fake, "não é zip");
        var spine = """<itemref idref="a"/>""";

        string Error(string path) => Assert.Throws<InvalidOperationException>(() => EpubReader.Read("arquivo", path)).Message;

        Assert.Contains("válido", Error(fake));
        Assert.Contains("falta", Error(Epub(Opf(Item("a", "a.xhtml"), spine))));
        Assert.Contains("só tem imagens", Error(Epub(Opf(Item("a", "a.xhtml"), spine), ("OPS/a.xhtml", Page("<img src=\"x.png\"/>")))));
        Assert.Contains("válido", Error(Epub(Opf(Item("a", "a.xhtml"), spine),
            ("OPS/a.xhtml", Page(string.Concat(Enumerable.Repeat("<div>", 20_000)) + "x")))));
    }

    private string Illustrated() => Epub(
        Opf(Item("capa", "capa.xhtml") + Item("a", "a.xhtml") + Item("f", "f.xhtml") + Item("nav", "nav.xhtml", extra: "properties=\"nav\"")
            + Item("c", "c.png", "image/png", "properties=\"cover-image\""), """<itemref idref="capa"/><itemref idref="a"/><itemref idref="f"/>"""),
        ("OPS/nav.xhtml", Page("<nav epub:type=\"toc\"><ol><li><a href=\"a.xhtml#c1\">Um</a></li><li><a href=\"a.xhtml#c2\">Dois</a></li><li><a href=\"f.xhtml\">Mapa</a></li></ol></nav>")),
        ("OPS/capa.xhtml", Page("<svg xmlns:xlink=\"http://www.w3.org/1999/xlink\"><image xlink:href=\"c.png\"/></svg>")),
        ("OPS/a.xhtml", Page("<h2 id=\"c1\">Um</h2><p>a <img src=\"img/1.png\" alt=\"&quot;A&quot; &lt;&amp; b\"/></p><p>&lt;img src=\"img/x\"</p><div><picture><img src=\"img/1.png\"/></picture></div>"
            + "<h2 id=\"c2\">Dois</h2><p>b</p><img src=\"ruim.png\"/><img src=\"v.svg\"/><img src=\"../../fora.png\"/><img src=\"bomba.png\"/>")),
        ("OPS/f.xhtml", Page("<svg xmlns:xlink=\"http://www.w3.org/1999/xlink\"><image xlink:href=\"grande.png\"/></svg>")),
        ("OPS/c.png", Picture), ("OPS/img/1.png", Picture), ("OPS/grande.png", Large), ("OPS/ruim.png", "não é imagem"), ("OPS/v.svg", "<svg/>"),
        ("OPS/bomba.png", Bomb()));

    private static readonly byte[] Large = Png(2472, 100);

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static byte[] Bomb()
    {
        var png = Png(1, 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 30_000);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 30_000);
        return png;
    }

    [Fact]
    public void Images_stay_in_their_chapters_and_unreadable_ones_are_counted()
    {
        var book = EpubReader.Read("arquivo", Illustrated());

        Assert.Equal(["Um", "Dois", "Mapa"], book.Chapters.Select(c => c.Title));
        Assert.Equal([2, 0, 1], book.Chapters.Select(c => LocalImages.Names(c.Html).Count()));
        Assert.Equal((4, 2), (book.SkippedImages, book.Images!.Count));
        var images = XDocument.Parse($"<r>{book.Chapters[0].Html}</r>").Descendants("img").ToList();
        Assert.Equal(["\"A\" <& b", ""], images.Select(i => i.Attribute("alt")!.Value));
        using var map = SKBitmap.Decode(book.Images[LocalImages.Names(book.Chapters[2].Html).Single()]);
        Assert.Equal((1236, 50), (map.Width, map.Height));
    }

    [Fact]
    public async Task Images_reach_both_books_and_come_back_after_a_lost_folder()
    {
        var ct = TestContext.Current.CancellationToken;
        var paths = new AppPaths(Path.Combine(_dir, "dados"));
        paths.EnsureCreated();
        var store = new LibraryStore(paths.Database);
        var importer = new LocalImporter(store, paths);
        var file = Illustrated();
        var work = importer.Import(file).Work;
        using var http = new PoliteHttpClient(TimeSpan.Zero);
        var exporter = new BookExporter(store, paths, http);

        void Complete(ExportedBook book)
        {
            Assert.Equal(0, book.MissingImages);
            var again = EpubReader.Read("arquivo", book.EpubPath!);
            Assert.Equal((0, 2), (again.SkippedImages, again.Images!.Count));
            Assert.Equal([2, 0, 1], again.Chapters.Select(c => LocalImages.Names(c.Html).Count()));

            var reader = new NovelShelf.Ebook.Tests.Kf8Reader(File.ReadAllBytes(book.Azw3Path));
            var html = System.Text.Encoding.UTF8.GetString(reader.Text);
            var embeds = System.Text.RegularExpressions.Regex.Matches(html, "<img src=\"kindle:embed:([0-9A-V]{4})\\?mime=image/jpeg\"").Select(m => m.Groups[1].Value).ToList();
            Assert.Equal(["0001", "0001", "0002"], embeds);
            Assert.DoesNotContain("local:", html);
            foreach (var index in new[] { 0, 1 })
                Assert.True(NovelShelf.Comics.CoverImage.IsJpeg(reader.Record((int)reader.FirstImageIndex + index)));
        }

        Complete(await exporter.ExportAsync(work.Id, ct: ct));

        Directory.Delete(importer.FolderFor(work), recursive: true);
        var poor = await exporter.ExportAsync(work.Id, ct: ct);
        Assert.Equal(2, poor.MissingImages);
        var text = EpubReader.Read("arquivo", poor.EpubPath!);
        Assert.Equal(0, text.SkippedImages);
        Assert.Contains("[imagem: \"A\"", XDocument.Parse($"<r>{text.Chapters[0].Html}</r>").Root!.Value);

        var back = importer.Import(file);
        Assert.Equal((false, 2), (back.Added, back.RestoredImages));
        Complete(await exporter.ExportAsync(work.Id, ct: ct));
        importer.Forget(work);
        Assert.Empty(Directory.GetDirectories(paths.Locals));
    }

    [Fact]
    public async Task Imported_epub_is_a_work_with_cover_and_language_in_the_exported_book()
    {
        var paths = new AppPaths(Path.Combine(_dir, "dados"));
        paths.EnsureCreated();
        var store = new LibraryStore(paths.Database);
        var importer = new LocalImporter(store, paths);
        var file = Epub(Opf(Item("a", "a.xhtml") + Item("c", "c.png", "image/png", "properties=\"cover-image\""), """<itemref idref="a"/>""",
            "<dc:creator>Autor</dc:creator><dc:language>en</dc:language>"),
            ("OPS/a.xhtml", Page("<p>a</p><img src=\"x.png\"/>")), ("OPS/c.png", Picture));

        var (work, added, skipped, _) = importer.Import(file);

        Assert.Equal((true, 1, "Livro", "Autor", "en"), (added, skipped, work.Title, work.Author, work.Language));
        Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(Assert.Single(Directory.GetFiles(importer.FolderFor(work)))));
        Assert.False(importer.Import(file).Added);
        using var http = new PoliteHttpClient(TimeSpan.Zero);
        var exported = await new BookExporter(store, paths, http).ExportAsync(work.Id, ct: TestContext.Current.CancellationToken);
        var again = EpubReader.Read("arquivo", exported.EpubPath!);
        Assert.Equal("en", again.Language);
        Assert.NotNull(again.Cover);
    }
}
