using System.Text;
using NovelShelf.Core.Comics;
using NovelShelf.Core.Import;
using NovelShelf.Core.Library;
using SkiaSharp;

namespace NovelShelf.Tests.Import;

public sealed class PdfPagesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-pdf-").FullName;
    private readonly AppPaths _paths;
    private readonly LibraryStore _store;
    private readonly ComicDownloader _downloader;
    private readonly LocalComicImporter _importer;

    public PdfPagesTests()
    {
        _paths = new AppPaths(Path.Combine(_dir, "dados"));
        _paths.EnsureCreated();
        _store = new LibraryStore(_paths.Database);
        _downloader = new ComicDownloader(_store, null!, _paths);
        _importer = new LocalComicImporter(_store, _paths, _downloader);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Pdf(string name, int pages, string box = "0 0 60 90", string trailer = "")
    {
        const string black = "0 0 0 rg 0 0 30 90 re f";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ', Enumerable.Range(4, pages).Select(i => $"{i} 0 R"))}] >>",
            $"<< /Length {black.Length} >>\nstream\n{black}\nendstream",
        };
        objects.AddRange(Enumerable.Repeat($"<< /Type /Page /Parent 2 0 R /MediaBox [{box}] /Contents 3 0 R >>", pages));

        var pdf = new StringBuilder($"%PDF-1.4\n% {name}\n");
        var offsets = new List<int>();
        foreach (var (index, body) in objects.Index())
        {
            offsets.Add(pdf.Length);
            pdf.Append($"{index + 1} 0 obj\n{body}\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        offsets.ForEach(o => pdf.Append($"{o:D10} 00000 n \n"));
        pdf.Append($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R {trailer} >>\nstartxref\n{xref}\n%%EOF\n");
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, pdf.ToString(), Encoding.ASCII);
        return path;
    }

    private LibraryNovel Import(string path)
    {
        var file = _importer.Inspect(path);
        return _importer.Import(file, file.Info.Series, ct: TestContext.Current.CancellationToken).Work;
    }

    [Fact]
    public void Pages_become_images_in_blocks_of_fifty()
    {
        var work = Import(Pdf("Obra 1.pdf", 101));

        var chapters = _store.GetComicChapters(work.Id);
        Assert.Equal(["Obra 1 — páginas 1 a 50", "Obra 1 — páginas 51 a 100", "Obra 1 — páginas 101 a 101"], chapters.Select(c => c.Title));
        Assert.Equal([50, 50, 1], chapters.Select(c => _downloader.PageFiles(work.Id, c).Count));
        using var page = SKBitmap.Decode(_downloader.PageFiles(work.Id, chapters[2])[0]);
        Assert.Equal((250, 375), (page.Width, page.Height));
        Assert.True(page.GetPixel(60, 180).Red < 30);
        Assert.True(page.GetPixel(190, 180).Red > 225);
    }

    [Fact]
    public void Pdf_files_of_a_series_are_one_work_in_order()
    {
        var work = Import(Pdf("Obra Vol 10.pdf", 1));

        Assert.Equal(work.Id, Import(Pdf("Obra Vol 2.pdf", 1)).Id);
        Assert.Equal(["Obra Vol 2", "Obra Vol 10"], _store.GetComicChapters(work.Id).Select(c => c.Title));
    }

    [Fact]
    public void Huge_page_is_rendered_within_the_limit()
    {
        var work = Import(Pdf("Mapa.pdf", 1, "0 0 14000 7000"));

        using var page = SKBitmap.Decode(_downloader.PageFiles(work.Id, _store.GetComicChapters(work.Id)[0])[0]);
        Assert.Equal((3000, 1500), (page.Width, page.Height));
    }

    [Fact]
    public void Long_strip_keeps_a_readable_width()
    {
        var work = Import(Pdf("Tira.pdf", 1, "0 0 800 8000"));

        using var page = SKBitmap.Decode(_downloader.PageFiles(work.Id, _store.GetComicChapters(work.Id)[0])[0]);
        Assert.Equal((1600, 16000), (page.Width, page.Height));
    }

    [Fact]
    public void Import_stopped_halfway_leaves_nothing_behind()
    {
        using var stop = new CancellationTokenSource();
        var file = _importer.Inspect(Pdf("Obra 1.pdf", 60));

        Assert.ThrowsAny<OperationCanceledException>(() => _importer.Import(file, "Obra", new StopAt("página 55 de 60", stop), stop.Token));

        Assert.Empty(_store.GetNovels());
        Assert.Empty(Directory.GetDirectories(_paths.Comics));
    }

    private sealed class StopAt(string message, CancellationTokenSource stop) : IProgress<string>
    {
        public void Report(string value)
        {
            if (value == message)
                stop.Cancel();
        }
    }

    [Fact]
    public void Protected_broken_or_oversized_pdf_says_why()
    {
        var hex = new string('0', 64);
        var secret = Pdf("Senha.pdf", 1, trailer: $"/ID [<00><00>] /Encrypt << /Filter /Standard /V 1 /R 2 /P -4 /O <{hex}> /U <{hex}> >>");
        var broken = Path.Combine(_dir, "Ruim.pdf");
        File.WriteAllText(broken, "não é um PDF");

        Assert.Contains("senha", Assert.Throws<InvalidOperationException>(() => _importer.Inspect(secret)).Message);
        Assert.Contains("corrompido", Assert.Throws<InvalidOperationException>(() => _importer.Inspect(broken)).Message);
        Assert.Contains("5000", Assert.Throws<InvalidOperationException>(() => _importer.Inspect(Pdf("Longo.pdf", 5001))).Message);
        Assert.Empty(_store.GetNovels());
    }

    [Fact]
    public void Pdf_broken_after_the_inspection_leaves_nothing_behind()
    {
        var path = Pdf("Obra 1.pdf", 1);
        var file = _importer.Inspect(path);
        File.WriteAllText(path, "estragou");

        Assert.Throws<InvalidOperationException>(() => _importer.Import(file, "Obra", ct: TestContext.Current.CancellationToken));

        Assert.Empty(_store.GetNovels());
        Assert.Empty(Directory.GetDirectories(_paths.Comics));
    }
}
