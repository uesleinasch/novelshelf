using System.Text;
using System.Xml.Linq;
using NovelShelf.Core.Import;

namespace NovelShelf.Tests.Import;

public sealed class TextFileReaderTests
{
    private static LocalBook Read(string text) => TextFileReader.Read("Livro", Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData("utf-8", false)]
    [InlineData("utf-8", true)]
    [InlineData("utf-16", true)]
    [InlineData("windows-1252", false)]
    public void Accents_survive_every_supported_encoding(string name, bool bom)
    {
        var encoding = name == "windows-1252" ? CodePagesEncodingProvider.Instance.GetEncoding(1252)! : Encoding.GetEncoding(name);
        byte[] content = [.. bom ? encoding.GetPreamble() : [], .. encoding.GetBytes("Ação e coração")];

        Assert.Equal("<p>Ação e coração</p>", Assert.Single(TextFileReader.Read("Livro", content).Chapters).Html);
    }

    [Fact]
    public void Headings_start_chapters_and_nothing_is_lost()
    {
        var book = Read("Dedicatória\nParte I\nCapítulo 1 - Começo\nUm\nDois\nCapítulo 2 foi citado aqui.\nCHAPTER 2\nTrês\nEpílogo");

        Assert.Equal(["Início", "Capítulo 1 - Começo", "CHAPTER 2", "Epílogo"], book.Chapters.Select(c => c.Title));
        Assert.Equal("<p>Dedicatória</p>", book.Chapters[0].Html);
        Assert.Equal("<p>Parte I</p>\n<p>Um</p>\n<p>Dois</p>\n<p>Capítulo 2 foi citado aqui.</p>", book.Chapters[1].Html);
    }

    [Fact]
    public void Hard_wrapped_lines_become_one_paragraph()
    {
        var book = Read("Capítulo 1\r\nprimeira linha\r\nsegunda linha\r\n\r\noutro parágrafo\r\n");

        Assert.Equal("<p>primeira linha segunda linha</p>\n<p>outro parágrafo</p>", Assert.Single(book.Chapters).Html);
    }

    [Fact]
    public void Markup_and_control_characters_give_valid_xhtml()
    {
        var html = Assert.Single(Read("a < b & c\u0001 \U0001F600").Chapters).Html;

        Assert.Equal("a < b & c \U0001F600", XDocument.Parse($"<r>{html}</r>").Root!.Value);
    }

    [Fact]
    public void Long_text_without_headings_is_split_in_parts()
    {
        var book = Read(string.Join('\n', Enumerable.Repeat(new string('a', 1000), 100)));

        Assert.Equal(["Parte 1", "Parte 2", "Parte 3"], book.Chapters.Select(c => c.Title));
        Assert.Equal(100, book.Chapters.Sum(c => c.Html.Split('\n').Length));
    }

    [Theory]
    [InlineData(" \n\n ")]
    [InlineData("PK\0\0")]
    public void Empty_or_binary_file_is_refused(string text) =>
        Assert.Throws<InvalidOperationException>(() => Read(text));
}
