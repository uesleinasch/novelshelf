using System.Security;
using System.Text.RegularExpressions;
using NovelShelf.Core.Library;

namespace NovelShelf.Core.Import;

public static partial class LocalImages
{
    public static string FolderFor(AppPaths paths, LibraryNovel work) => Path.Combine(paths.Locals, work.BookId, "img");

    internal static string Mark(string name, string alt) => $"<img src=\"local:{name}\" alt=\"{SecurityElement.Escape(alt)}\" />";

    public static IEnumerable<string> Names(string html) => Marked().Matches(html).Select(m => m.Groups[1].Value);

    internal static string Replace(string html, Func<string, string, string> tag) =>
        Marked().Replace(html, m => tag(m.Groups[1].Value, m.Groups[2].Value));

    [GeneratedRegex("""<img src="local:([0-9a-f]{32}\.jpg)" alt="([^"]*)" />""")]
    private static partial Regex Marked();
}
