namespace NovelShelf.Ebook;

public sealed record BookContent(
    string Identifier,
    string Title,
    string? Author,
    string Language,
    string? Description,
    DateTimeOffset Modified,
    byte[]? CoverJpeg,
    IReadOnlyList<BookChapter> Chapters,
    BookStyle? Style = null,
    IReadOnlyList<BookImage>? Images = null)
{
    public BookStyle EffectiveStyle => Style ?? BookStyle.Default;

    public string Css => EffectiveStyle.ToCss() + (Images is { Count: > 0 } ? "\nimg { max-width: 100%; }\n" : "");

    public string ChapterBody(BookChapter chapter) => EffectiveStyle.ShowsHeading
        ? $"<h1>{System.Security.SecurityElement.Escape(chapter.Title)}</h1>\n{chapter.XhtmlBody}"
        : chapter.XhtmlBody;
}

public sealed record BookChapter(string Title, string XhtmlBody);

public sealed record BookImage(string Name, byte[] Jpeg)
{
    public string Path => $"img/{Name}";
}
