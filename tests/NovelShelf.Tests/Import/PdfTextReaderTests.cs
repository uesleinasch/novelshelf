using System.Text;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using SkiaSharp;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Outline.Destinations;
using UglyToad.PdfPig.Writer;

namespace NovelShelf.Tests.Import;

public sealed class PdfTextReaderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-pdftext-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed record Text(string Value, double X, double Y);

    private string Pdf(IEnumerable<Text[]> pages, TextRenderingMode mode = TextRenderingMode.Fill, byte[]? picture = null, params (string Title, int Page)[] marks)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        foreach (var texts in pages)
        {
            var page = builder.AddPage(PageSize.A4);
            if (picture is not null)
                page.AddPng(picture, page.PageSize);
            page.SetTextRenderingMode(mode);
            foreach (var text in texts)
                page.AddText(text.Value, 11, new PdfPoint(text.X, text.Y), font);
        }
        if (marks.Length > 0)
            builder.Bookmarks = new Bookmarks(marks.Select(m => new DocumentBookmarkNode(m.Title, 0,
                new ExplicitDestination(m.Page, ExplicitDestinationType.FitPage, ExplicitDestinationCoordinates.Empty), [])).ToList());
        var path = Path.Combine(_dir, $"{Guid.NewGuid():N}.pdf");
        File.WriteAllBytes(path, builder.Build());
        return path;
    }

    private static Text[] Lines(params string[] lines) => lines.Select((l, i) => new Text(l.TrimStart(), l.StartsWith(' ') ? 90 : 70, 700 - i * 14)).ToArray();

    private const string Long = "uma linha comprida o bastante para ocupar a largura toda da coluna de texto";

    private static byte[] Picture()
    {
        using var bitmap = new SKBitmap(20, 30);
        bitmap.Erase(SKColors.Gray);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    [Fact]
    public void Lines_hyphens_and_page_breaks_become_paragraphs()
    {
        var book = PdfTextReader.Read("Livro", Pdf([
            Lines($"  {Long} para-", $"lelo {Long} e disse-", $"lhe {Long} guarda-", "chuva. Fim do primeiro.", $"  Segundo {Long}", $"{Long} que segue"),
            Lines($"na outra {Long}", "e acaba.", "  Ela disse e usou o guarda-chuva & <nada>."),
        ]));

        Assert.Equal(
            $"<p>{Long} paralelo {Long} e disse-lhe {Long} guarda-chuva. Fim do primeiro.</p>\n<p>Segundo {Long} {Long} que segue na outra {Long} e acaba.</p>\n<p>Ela disse e usou o guarda-chuva &amp; &lt;nada&gt;.</p>",
            Assert.Single(book.Chapters).Html);
    }

    [Fact]
    public void Running_titles_and_page_numbers_leave_but_chapter_titles_stay()
    {
        var pages = Enumerable.Range(1, 6).Select(n => new[]
        {
            new Text("Nome do livro", 250, 800),
            new Text($"Texto {n} {Long}.", 70, 600),
            new Text($"Chapter {n * 10}", 250, 760),
            new Text($"Folha {n + 4} de 90", 280, 40),
        });

        var book = PdfTextReader.Read("Livro", Pdf(pages));

        Assert.Equal(Enumerable.Range(1, 6).Select(n => ($"Chapter {n * 10}", $"<p>Texto {n} {Long}.</p>")), book.Chapters.Select(c => (c.Title, c.Html)));
    }

    [Fact]
    public void Numbered_titles_notes_and_first_lines_are_not_running_titles()
    {
        var pages = Enumerable.Range(1, 4).Select(n => new[]
        {
            new Text($"Chapter {n}", 250, 780),
            new Text("- Sim.", 70, 740), new Text($"Texto {n} {Long}.", 70, 726), new Text($"{Long}.", 70, 712),
            new Text($"Ibid., p. {n + 11}.", 70, 90),
            new Text(new[] { "iv", "v", "vi", "vii" }[n - 1], 290, 40),
        });

        var book = PdfTextReader.Read("Livro", Pdf(pages));

        Assert.Equal(["Chapter 1", "Chapter 2", "Chapter 3", "Chapter 4"], book.Chapters.Select(c => c.Title));
        Assert.All(book.Chapters.Index(), c =>
        {
            Assert.Contains("- Sim.", c.Item.Html);
            Assert.EndsWith($"<p>Ibid., p. {c.Index + 12}.</p>", c.Item.Html);
        });
    }

    [Fact]
    public void Hyphenated_syllables_that_look_like_pronouns_are_joined()
    {
        var html = Assert.Single(PdfTextReader.Read("Livro", Pdf([
            Lines($"{Long} horizon-", $"te {Long} per-", $"na {Long} disse-", $"me {Long} disse tudo."),
        ])).Chapters).Html;

        foreach (var word in new[] { "horizonte", "perna", "disse-me" })
            Assert.Contains($" {word} ", html);
    }

    [Fact]
    public void Letters_drawn_twice_for_bold_come_once()
    {
        var html = Assert.Single(PdfTextReader.Read("Livro", Pdf([[new("Forte.", 70, 700), new("Forte.", 70.2, 700)]])).Chapters).Html;

        Assert.Equal("<p>Forte.</p>", html);
    }

    [Fact]
    public void Edge_text_that_is_not_repeated_three_times_stays()
    {
        var html = string.Concat(PdfTextReader.Read("Livro", Pdf([[new("Aviso raro", 70, 800), new("Um.", 70, 500)], [new("Aviso raro", 70, 800), new("Dois.", 70, 500)]])).Chapters.Select(c => c.Html));

        Assert.Equal(2, html.Split("Aviso raro").Length - 1);
    }

    [Fact]
    public void Bookmarks_split_the_chapters_without_losing_text()
    {
        var book = PdfTextReader.Read("Livro", Pdf([Lines("Rosto."), Lines("Parte A"), Lines("Abertura", "", "Um."), Lines("Dois.")],
            marks: [("Parte A", 2), ("Abertura", 3), ("Encerramento", 4)]));

        Assert.Equal([("Início", "<p>Rosto.</p>"), ("Abertura", "<p>Parte A</p>\n<p>Um.</p>"), ("Encerramento", "<p>Dois.</p>")],
            book.Chapters.Select(c => (c.Title, c.Html)));
    }

    [Fact]
    public void Text_and_scanned_files_are_told_apart()
    {
        var text = Enumerable.Repeat(Lines(Long, Long, Long, Long, Long), 2).ToList();

        Assert.True(PdfTextReader.LooksLikeText(Pdf(text)));
        Assert.False(PdfTextReader.LooksLikeText(Pdf(text, TextRenderingMode.Neither)));
        Assert.False(PdfTextReader.LooksLikeText(Pdf(text, picture: Picture())));
        Assert.False(PdfTextReader.LooksLikeText(Pdf([[]], picture: Picture())));
        Assert.True(PdfTextReader.LooksLikeText(Pdf([[], Lines("Assinado."), .. text.Take(1)])));
    }

    [Fact]
    public void Imported_file_is_one_work_whatever_the_way()
    {
        var paths = new AppPaths(Path.Combine(_dir, "dados"));
        paths.EnsureCreated();
        var store = new LibraryStore(paths.Database);
        var books = new LocalImporter(store, paths);
        var comics = new LocalComicImporter(store, paths, new ComicDownloader(store, null!, paths));
        var asText = Pdf([Lines(Long, Long, Long, Long)]);
        var asPages = Pdf([Lines("Curto.")]);

        var file = comics.Inspect(asText);
        Assert.True(file.LooksLikeText);
        var (book, added, _, _) = books.Import(asText);
        Assert.True(added);
        Assert.Equal(book.Id, comics.Inspect(asText).Work?.Id);
        Assert.Equal((book.Id, ComicImport.AlreadyThere), (comics.Import(file, "Série", ct: TestContext.Current.CancellationToken).Work.Id, comics.Import(file, "Série", ct: TestContext.Current.CancellationToken).Result));

        var comic = comics.Import(comics.Inspect(asPages), "Série", ct: TestContext.Current.CancellationToken).Work;
        var again = books.Import(asPages);
        Assert.Equal((comic.Id, false), (again.Work.Id, again.Added));
        Assert.Equal(2, store.GetNovels().Count);
        Assert.Single(Directory.GetDirectories(paths.Locals));
    }

    [Fact]
    public void Broken_or_textless_pdf_says_why()
    {
        var broken = Path.Combine(_dir, "ruim.pdf");
        File.WriteAllText(broken, "não é um PDF", Encoding.UTF8);

        Assert.Contains("não pôde ser lido", Assert.Throws<InvalidOperationException>(() => PdfTextReader.Read("Livro", broken)).Message);
        Assert.False(PdfTextReader.LooksLikeText(broken));
        Assert.Contains("não tem texto", Assert.Throws<InvalidOperationException>(() => PdfTextReader.Read("Livro", Pdf([[]], picture: Picture()))).Message);
    }
}
