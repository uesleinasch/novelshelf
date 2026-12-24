using NovelShelf.Core.Import;

namespace NovelShelf.App.ViewModels;

public sealed class SeriesChoice(IReadOnlyList<ComicFile> files)
{
    public IReadOnlyList<ComicFile> Files { get; } = files;
    public bool IsPdf { get; } = LocalComicImporter.IsPdf(files[0].Path);
    public bool AsText { get; set; } = files[0].LooksLikeText;
    public string? Name { get; set; } = files[0].Info.Series;
    public string Chosen => string.IsNullOrWhiteSpace(Name) ? Files[0].Info.Series : Name.Trim();
    public string Summary => string.Join(", ", Files.Select(f => Path.GetFileName(f.Path)));
}
