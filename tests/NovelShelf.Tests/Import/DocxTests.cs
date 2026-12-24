using System.IO.Compression;
using System.Text;
using NovelShelf.Core.Books;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using SkiaSharp;

namespace NovelShelf.Tests.Import;

public sealed class DocxTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-docx-").FullName;
    private readonly AppPaths _paths;
    private readonly LibraryStore _store;
    private readonly LocalImporter _importer;

    public DocxTests()
    {
        _paths = new AppPaths(Path.Combine(_dir, "dados"));
        _paths.EnsureCreated();
        _store = new LibraryStore(_paths.Database);
        _importer = new LocalImporter(_store, _paths);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string P(string text, string? style = null) => Raw($"<w:r><w:t xml:space=\"preserve\">{text}</w:t></w:r>", style);

    private static string Raw(string runs, string? style = null) =>
        $"<w:p>{(style is null ? "" : $"<w:pPr><w:pStyle w:val=\"{style}\"/></w:pPr>")}{runs}</w:p>";

    private static string Note(int id) => $"<w:r><w:footnoteReference w:id=\"{id}\"/></w:r>";

    private static string Picture(string attribute) =>
        $"<w:p><w:r><w:drawing><wp:inline><wp:docPr id=\"1\" name=\"i\" descr=\"Um mapa\"/><a:graphic><a:graphicData><pic:pic><pic:blipFill><a:blip {attribute}/></pic:blipFill></pic:pic></a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>";

    private string Docx(string body, string? footnotes = null, string? core = null, string media = "", params (string Name, byte[] Content)[] extra)
    {
        const string ns = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" "
            + "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"";
        const string rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.docx");
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, byte[] content)
        {
            using var stream = zip.CreateEntry(name).Open();
            stream.Write(content);
        }
        void Xml(string name, string xml) => Add(name, Encoding.UTF8.GetBytes(xml));
        Xml("[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"png\" ContentType=\"image/png\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>");
        Xml("_rels/.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"r1\" Type=\"{rel}/officeDocument\" Target=\"word/document.xml\"/></Relationships>");
        Xml("word/document.xml", $"<w:document {ns}><w:body>{body}</w:body></w:document>");
        Xml("word/styles.xml", $"<w:styles {ns}>" + string.Concat(new[] { ("Ttulo1", "heading 1"), ("Ttulo2", "heading 2"), ("Sumrio1", "toc 1") }
            .Select(s => $"<w:style w:type=\"paragraph\" w:styleId=\"{s.Item1}\"><w:name w:val=\"{s.Item2}\"/></w:style>")) + "</w:styles>");
        Xml("word/_rels/document.xml.rels", $"<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"s\" Type=\"{rel}/styles\" Target=\"styles.xml\"/>"
            + $"<Relationship Id=\"f\" Type=\"{rel}/footnotes\" Target=\"footnotes.xml\"/>{media}</Relationships>");
        Xml("word/footnotes.xml", $"<w:footnotes {ns}>{footnotes}</w:footnotes>");
        if (core is not null)
            Xml("docProps/core.xml", $"<cp:coreProperties xmlns:cp=\"http://schemas.openxmlformats.org/package/2006/metadata/core-properties\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\">{core}</cp:coreProperties>");
        foreach (var (name, content) in extra)
            Add(name, content);
        return path;
    }

    private static string Media(string id, string target, string more = "") =>
        $"<Relationship Id=\"{id}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"{target}\" {more}/>";

    private static byte[] Image(int width = 30)
    {
        using var bitmap = new SKBitmap(width, 40);
        bitmap.Erase(SKColors.Gray);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [Fact]
    public void Headings_become_chapters_and_the_lone_top_heading_is_the_book_name()
    {
        var book = DocxReader.Read("arquivo", Docx(
            P("Meu livro", "Ttulo1") + P("Capítulo 1\t3", "Sumrio1") + P("Dedicatória") +
            P("A chegada", "Ttulo2") + Raw("<w:r><w:rPr><w:b/></w:rPr><w:t>Forte</w:t></w:r><w:r><w:t> e fraco &amp; só</w:t></w:r>") +
            P("A partida", "Ttulo2") + P("Fim"),
            core: "<dc:title>Título de verdade</dc:title><dc:creator>Autora</dc:creator>"));

        Assert.Equal(("Título de verdade", "Autora"), (book.Title, book.Author));
        Assert.Equal([new("Meu livro", "<p>Dedicatória</p>"), new("A chegada", "<p><strong>Forte</strong> e fraco &amp; só</p>"), new("A partida", "<p>Fim</p>")], book.Chapters);
    }

    [Fact]
    public void Heading_without_text_stays_in_the_next_chapter()
    {
        var book = DocxReader.Read("arquivo", Docx(
            P("Capítulo 1", "Ttulo1") + Raw("<w:r><w:t>O</w:t><w:br/><w:t>início</w:t></w:r>", "Ttulo1") + P("Texto") + P("Epílogo", "Ttulo1")));

        Assert.Equal([new("O início", "<h1>Capítulo 1</h1>\n<p>Texto</p>"), new("Epílogo", "<h1>Epílogo</h1>")], book.Chapters);
    }

    [Fact]
    public void Without_headings_chapter_lines_or_length_split_the_book()
    {
        var lines = DocxReader.Read("arquivo", Docx(P("Abertura") + P("Capítulo 1") + P("Um") + P("Capítulo 2 - Volta") + P("Dois")));
        Assert.Equal(["Início", "Capítulo 1", "Capítulo 2 - Volta"], lines.Chapters.Select(c => c.Title));

        Assert.Equal([new("arquivo", "<p>Só texto</p>")], DocxReader.Read("arquivo", Docx(P("Só texto"))).Chapters);

        var paragraph = new string('a', 15_000);
        var parts = DocxReader.Read("arquivo", Docx(string.Concat(Enumerable.Repeat(P(paragraph), 5))));
        Assert.Equal(["Parte 1", "Parte 2", "Parte 3"], parts.Chapters.Select(c => c.Title));
        Assert.Equal(75_000, parts.Chapters.Sum(c => c.Html.Count(x => x == 'a')));
    }

    [Fact]
    public void Notes_go_to_the_chapter_that_cites_them_and_tables_keep_every_cell()
    {
        static string Foot(int id, string text) => $"<w:footnote w:id=\"{id}\">{P(text)}</w:footnote>";
        static string Cell(string content) => $"<w:tc>{content}</w:tc>";
        var book = DocxReader.Read("arquivo", Docx(
            Raw("<w:r><w:t>Um</w:t></w:r>" + Note(1), "Ttulo1") + Raw("<w:r><w:t>Texto</w:t></w:r>" + Note(2)) +
            P("Dois", "Ttulo1") + "<w:tbl><w:tr>" + Cell(P("a") + P("b")) + Cell(P("c")) + "</w:tr><w:tr>" + Cell(P("d")) + Cell(Raw("<w:r><w:t>e</w:t></w:r>" + Note(3))) + "</w:tr></w:tbl>",
            Foot(1, "nota do título") + Foot(2, "nota do texto") + Foot(3, "nota da tabela")));

        Assert.Equal(["Um", "Dois"], book.Chapters.Select(c => c.Title));
        Assert.Equal("<h1>Um<sup>[1]</sup></h1>\n<p>Texto<sup>[2]</sup></p>\n<p>[1] nota do título </p>\n<p>[2] nota do texto </p>", book.Chapters[0].Html);
        Assert.Equal("<p>a</p>\n<p>b</p>\n<p>c</p>\n<p>d | e[3]</p>\n<p>[3] nota da tabela </p>", book.Chapters[1].Html);
    }

    [Fact]
    public void Text_inside_tags_the_converter_does_not_know_is_kept()
    {
        const string math = "xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\"";
        static string Run(string text) => $"<w:r><w:t>{text}</w:t></w:r>";
        var book = DocxReader.Read("arquivo", Docx(
            Raw(Run("Figura ") + $"<w:fldSimple w:instr=\"SEQ\">{Run("7")}</w:fldSimple>") +
            Raw($"<m:oMath {math}><m:r><m:t>x</m:t></m:r><m:f><m:num><m:r><m:t>1</m:t></m:r></m:num><m:den><m:r><m:t>2</m:t></m:r></m:den></m:f></m:oMath>") +
            Raw($"<w:bdo w:val=\"rtl\">{Run("lado")}</w:bdo>") +
            Raw($"<w:r><w:ruby><w:rt>{Run("かん")}</w:rt><w:rubyBase>{Run("漢")}</w:rubyBase></w:ruby></w:r>") +
            $"<w:sdt><w:sdtContent>{P("caixa")}</w:sdtContent></w:sdt>" + Raw($"<w:ins>{Run("novo")}</w:ins><w:del><w:r><w:delText>velho</w:delText></w:r></w:del>")));

        Assert.Equal("<p>Figura 7</p>\n<p>x1/2</p>\n<p>lado</p>\n<p>漢</p>\n<p>caixa</p>\n<p>novo</p>", Assert.Single(book.Chapters).Html);
    }

    [Fact]
    public void Formulas_keep_their_meaning_as_text()
    {
        static string R(string text) => $"<m:r><m:t>{text}</m:t></m:r>";
        var book = DocxReader.Read("arquivo", Docx(Raw("<m:oMath xmlns:m=\"http://schemas.openxmlformats.org/officeDocument/2006/math\">"
            + $"<m:sSup><m:e>{R("x")}</m:e><m:sup>{R("2")}</m:sup></m:sSup>{R("+")}"
            + $"<m:d><m:dPr><m:begChr m:val=\"[\"/><m:endChr m:val=\"]\"/></m:dPr><m:e>{R("y")}</m:e></m:d>{R("+")}"
            + $"<m:f><m:num>{R("a+b")}</m:num><m:den>{R("3")}</m:den></m:f>{R("+")}<m:rad><m:deg/><m:e>{R("9")}</m:e></m:rad></m:oMath>")));

        Assert.Equal("<p>x^2+[y]+(a+b)/3+√9</p>", Assert.Single(book.Chapters).Html);
    }

    [Fact]
    public void Superscript_stays_in_the_title_and_the_title_comes_once()
    {
        var book = DocxReader.Read("arquivo", Docx(
            Raw("<w:r><w:t>1</w:t></w:r><w:r><w:rPr><w:vertAlign w:val=\"superscript\"/></w:rPr><w:t>ª</w:t></w:r><w:r><w:t xml:space=\"preserve\"> Parte</w:t></w:r>", "Ttulo1") + P("Um") + P("Fim", "Ttulo1") + P("Dois")));

        Assert.Equal([new("1ª Parte", "<p>Um</p>"), new("Fim", "<p>Dois</p>")], book.Chapters);
    }

    [Fact]
    public void Repeated_notes_and_links_do_not_multiply_the_text()
    {
        var note = new string('n', 1_000_000);
        var address = new string('u', 1_000_000);
        var link = "<w:hyperlink r:id=\"l\"><w:r><w:t>x</w:t></w:r></w:hyperlink>";
        var path = Docx(Raw(string.Concat(Enumerable.Repeat(Note(1) + link, 3000))), $"<w:footnote w:id=\"1\">{P(note)}</w:footnote>",
            media: $"<Relationship Id=\"l\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"http://{address}\" TargetMode=\"External\"/>");

        var html = string.Concat(DocxReader.Read("arquivo", path).Chapters.Select(c => c.Html));

        Assert.Equal((1_000_000, 3000), (html.Count(c => c == 'n'), html.Count(c => c == 'x')));
    }

    [Fact]
    public void Strange_file_extension_inside_the_zip_is_ignored() =>
        Assert.Single(DocxReader.Read("arquivo", Docx(P("Texto"), extra: ("word/a.x\u0001", [1]))).Chapters);

    [Fact]
    public void Images_enter_the_book_and_come_back_on_reimport()
    {
        var path = Docx(P("Antes") + Picture("r:embed=\"ok\"") + Picture("r:embed=\"ruim\"") + Picture("r:link=\"fora\"") + P("Depois"),
            media: Media("ok", "media/image1.png") + Media("ruim", "media/image2.emf") + Media("fora", "file:///etc/hostname", "TargetMode=\"External\""),
            extra: [("word/media/image1.png", Image()), ("word/media/image2.emf", [1, 2, 3])]);

        var (work, added, skipped, _) = _importer.Import(path);

        Assert.Equal((true, 2), (added, skipped));
        var html = Assert.Single(_store.GetChapters(work.Id)).Html;
        var name = Assert.Single(LocalImages.Names(html));
        Assert.Contains("alt=\"Um mapa\"", html);
        Assert.True(html.IndexOf("Antes") < html.IndexOf("<img") && html.IndexOf("<img") < html.IndexOf("Depois"));
        Assert.Single(Directory.GetFiles(_importer.FolderFor(work), "*.docx"));

        var file = Path.Combine(LocalImages.FolderFor(_paths, work), name);
        File.Delete(file);
        Assert.Equal((false, 1), (_importer.Import(path) is var again ? (again.Added, again.RestoredImages) : default));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Replacing_the_file_replaces_its_images()
    {
        string With(int width) => Docx(P("Texto") + Picture("r:embed=\"ok\""), media: Media("ok", "media/image1.png"), extra: ("word/media/image1.png", Image(width)));
        var work = _importer.Import(With(30)).Work;
        var folder = LocalImages.FolderFor(_paths, work);
        var old = Assert.Single(Directory.GetFiles(folder));

        Assert.True(_importer.Replace(work.Id, With(50)).Replaced);

        var name = Assert.Single(LocalImages.Names(Assert.Single(_store.GetChapters(work.Id)).Html));
        Assert.Equal(Path.Combine(folder, name), Assert.Single(Directory.GetFiles(folder)));
        Assert.NotEqual(old, Path.Combine(folder, name));
        Assert.Single(Directory.GetFiles(_importer.FolderFor(work)));
    }

    [Theory]
    [InlineData("bomba", "passa do tamanho")]
    [InlineData("fundo demais", "não é um DOCX válido")]
    [InlineData("com DTD", "não é um DOCX válido")]
    [InlineData("quebrado", "não é um DOCX válido")]
    [InlineData("zip qualquer", "não é um DOCX válido")]
    [InlineData("não é zip", "não é um DOCX válido")]
    [InlineData("vazio", "não tem texto")]
    [InlineData("senha", "documento antigo")]
    [InlineData("doc", "formato antigo")]
    public void Bad_file_gives_a_clear_error_and_leaves_nothing_behind(string problem, string message)
    {
        var path = problem switch
        {
            "bomba" => Docx(P("Texto"), extra: ("word/extra.xml", Encoding.UTF8.GetBytes("<a>" + new string(' ', 51 * 1024 * 1024) + "</a>"))),
            "fundo demais" => Docx(string.Concat(Enumerable.Repeat("<w:tbl><w:tr><w:tc>", 5000)) + P("x") + string.Concat(Enumerable.Repeat("</w:tc></w:tr></w:tbl>", 5000))),
            "com DTD" => Docx(P("Texto"), extra: ("word/extra.xml", "<!DOCTYPE a [<!ENTITY b \"c\">]><a>&b;</a>"u8.ToArray())),
            "quebrado" => Docx("<w:p>"),
            "vazio" => Docx(P(" ")),
            _ => Path.Combine(_dir, problem == "doc" ? "livro.doc" : "livro.docx"),
        };
        if (problem == "zip qualquer")
            using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
                zip.CreateEntry("leia.txt");
        else if (!File.Exists(path))
            File.WriteAllBytes(path, problem == "não é zip" ? [1, 2, 3, 4] : [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]);

        var error = Assert.Throws<InvalidOperationException>(() => _importer.Import(path));

        Assert.Contains(message, error.Message);
        Assert.Empty(_store.GetNovels());
    }
}
