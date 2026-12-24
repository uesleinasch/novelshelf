using System.IO.Compression;
using NovelShelf.Core.Books;
using NovelShelf.Core.Html;
using NovelShelf.Core.Library;
using NovelShelf.Core.Net;
using NovelShelf.Core.Sources;
using NovelShelf.Sources.Illusia;

namespace NovelShelf.Tests.Library;

public sealed class CleanupRulesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("novelshelf-cleanup-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Clean(string html, string rules) => ChapterHtmlSanitizer.Clean(html, CleanupRules.Parse(rules));

    [Theory]
    [InlineData("<p>Um.</p>\n<p>LEIA em <em>site</em>.com</p>\n<p>Dois.</p>", "leia em site", "<p>Um.</p>\n<p>Dois.</p>")]
    [InlineData("<p>Um.<br />Leia em site<br />Dois.</p>", "Leia em", "<p>Um.<br />Dois.</p>")]
    [InlineData("<p>Um.<br />Leia em site</p>", "Leia em", "<p>Um.</p>")]
    [InlineData("<p><strong>Leia em site<br />Dois.</strong></p>", "Leia em", "<p><strong>Dois.</strong></p>")]
    [InlineData("<blockquote><p><b>Leia&#160;em &lt;site&gt;</b></p>\n</blockquote>\n<p>Um.</p>", "leia em <site>", "<p>Um.</p>")]
    [InlineData("<p>Um.</p>\n<p>Aviso 12</p>", "/^aviso \\d+$/", "<p>Um.</p>")]
    [InlineData("<p>Leia <img src=\"local:a.jpg\" alt=\"x\" /></p>", "leia", "<p><img src=\"local:a.jpg\" alt=\"x\" /></p>")]
    public void Matching_lines_leave_and_the_rest_stays(string html, string rules, string expected) => Assert.Equal(expected, Clean(html, rules));

    [Theory]
    [InlineData("<p>Um </p><p></p>\n<p>a &amp; b&#160;</p>", "não existe")]
    [InlineData("<p>Leia aqui.</p>\n<p>Leia ali.</p>", "leia")]
    [InlineData("<p>Aviso 12 dias depois</p>", "/^aviso \\d+$/")]
    [InlineData("<p>Um.</p>", " \n ")]
    public void Html_is_identical_without_a_match_or_when_nothing_would_be_left(string html, string rules)
    {
        var removed = new int[1];
        Assert.Equal(html, ChapterHtmlSanitizer.Clean(html, CleanupRules.Parse(rules), removed));
        Assert.Equal(0, removed[0]);
    }

    [Theory]
    [InlineData("Combos Pagos", "Combos pagos não faltavam na taverna.")]
    [InlineData("10 Capítulos / Partes – R$ 25,00", "10 capítulos / partes do mapa estavam sobre a mesa.")]
    [InlineData("1 Capítulo / Parte – R$ 3,00", "Capítulo 1 / Parte 2")]
    [InlineData("Para quantidades personalizadas, o valor de cada capítulo é R$ 3,00", "Para quantidades maiores, o ferreiro cobrava mais.")]
    [InlineData("Ex: A pessoa quer contratar 12 capítulos, então paga", "A pessoa quer contratar 12 guardas.")]
    [InlineData("Ps.: Como em a Lenda dos Heróis Galácticos a maioria dos capítulos é longa", "Ps.: Como em a Lenda dos Heróis, ele voltou.")]
    [InlineData("Chave Pix: alguém@exemplo.test", "A chave Pix: era isso que faltava.")]
    [InlineData("01234567-89ab-cdef-0123-456789abcdef", "O código era 01234567-89ab-cdef-0123-456789abcdef.")]
    public void Illusia_rules_take_the_notice_and_keep_the_story(string notice, string story)
    {
        using var http = new PoliteHttpClient(TimeSpan.Zero);
        INovelSource source = new IllusiaSource(http);

        Assert.Equal($"<p>{story}</p>", Clean($"<p>{notice}</p>\n<p>{story}</p>", source.CleanupRules));
    }

    [Theory]
    [InlineData("/(/")]
    [InlineData("/(a)\\1/")]
    [InlineData("/x*/")]
    public void Invalid_rule_is_refused_and_not_stored(string rule)
    {
        var (store, novel) = Novel("fake");
        store.SetCleanupRules(novel.Id, "antiga");

        Assert.Contains(rule, Assert.Throws<FormatException>(() => store.SetCleanupRules(novel.Id, $"boa\n{rule}")).Message);
        Assert.Equal("antiga", store.GetCleanupRules(novel.Id));
    }

    [Fact]
    public void Only_a_real_change_in_a_sent_novel_asks_for_resend()
    {
        var (store, novel) = Novel("fake");
        bool Resend() => store.GetNovel(novel.Id)!.NeedsResend;

        store.SetCleanupRules(novel.Id, "um");
        Assert.False(Resend());
        store.MarkSent(novel.Id, 1);
        store.SetCleanupRules(novel.Id, " um \r\n\r\n");
        Assert.False(Resend());
        store.SetCleanupRules(novel.Id, "");
        Assert.True(Resend());
        Assert.Null(store.GetCleanupRules(novel.Id));
    }

    [Theory]
    [InlineData("illusia", false)]
    [InlineData("novelmania", true)]
    public async Task Book_is_cleaned_and_the_library_is_not(string sourceId, bool keepsNotice)
    {
        var ct = TestContext.Current.CancellationToken;
        var (store, novel) = Novel(sourceId);
        const string html = "<p>História.</p>\n<p>Combos Pagos</p>\n<p>Leia em site</p>\n<p>Leia em outro</p>";
        store.AddChapter(novel.Id, 0, new ChapterPage(new Uri("https://fake.test/1"), "Um", html, null));
        store.SetCleanupRules(novel.Id, "nada\nleia em");
        using var http = new PoliteHttpClient(TimeSpan.Zero);
        var exporter = new BookExporter(store, new AppPaths(_dir), http, new SourceRegistry([new IllusiaSource(http)]));

        var preview = exporter.PreviewCleanup(novel.Id, store.GetCleanupRules(novel.Id), ct);
        Assert.Equal(keepsNotice ? 0 : 1, preview.BuiltIn);
        Assert.Equal([("nada", 0), ("leia em", 2)], preview.Own);

        var book = await exporter.ExportAsync(novel.Id, ct: ct);
        using var epub = ZipFile.OpenRead(book.EpubPath!);
        var text = string.Concat(epub.Entries.Where(e => e.Name.EndsWith("html")).Select(e => new StreamReader(e.Open()).ReadToEnd()));
        Assert.Contains("História.", text);
        Assert.DoesNotContain("Leia em", text);
        Assert.Equal(keepsNotice, text.Contains("Combos Pagos"));
        Assert.Equal(html, Assert.Single(store.GetChapters(novel.Id)).Html);
    }

    private (LibraryStore Store, LibraryNovel Novel) Novel(string source)
    {
        var paths = new AppPaths(_dir);
        paths.EnsureCreated();
        var store = new LibraryStore(paths.Database);
        return (store, store.Upsert(new NovelDetails(source, "x", new Uri("https://fake.test/x"), "X", null, null, null, [], null, 1, null)));
    }

    [Fact]
    public void Space_inside_a_tag_of_the_story_survives_a_removal_elsewhere() =>
        Assert.Equal("<p>Ele<em> </em>voltou.</p>", ChapterHtmlSanitizer.Clean(
            "<p>Ele<em> </em>voltou.</p>\n<blockquote><p><strong>Aviso</strong><em> </em></p>\n</blockquote>", CleanupRules.Parse("aviso")));
}
