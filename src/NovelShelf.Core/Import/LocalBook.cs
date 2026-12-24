namespace NovelShelf.Core.Import;

public sealed record LocalChapter(string Title, string Html);

public sealed record LocalBook(
    string Title,
    IReadOnlyList<LocalChapter> Chapters,
    string? Author = null,
    string? Synopsis = null,
    string? Language = null,
    byte[]? Cover = null,
    int SkippedImages = 0,
    IReadOnlyDictionary<string, byte[]>? Images = null);
