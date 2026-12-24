namespace NovelShelf.Core.Library;

public sealed record AppPaths(string Root)
{
    public static AppPaths Default { get; } = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create),
        "NovelShelf"));

    public string Database => Path.Combine(Root, "library.db");
    public string Covers => Path.Combine(Root, "covers");
    public string Books => Path.Combine(Root, "books");
    public string Comics => Path.Combine(Root, "comics");
    public string Locals => Path.Combine(Root, "locais");
    public string Settings => Path.Combine(Root, "settings.json");
    public string PendingRestore => Path.Combine(Root, "restore");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(Covers);
        Directory.CreateDirectory(Books);
        Directory.CreateDirectory(Comics);
    }
}
