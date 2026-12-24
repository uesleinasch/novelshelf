namespace NovelShelf.Core.Import;

public sealed record LocalChapter(string Title, string Html);

public sealed record LocalBook(string Title, IReadOnlyList<LocalChapter> Chapters);
