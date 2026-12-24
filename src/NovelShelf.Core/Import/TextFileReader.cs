using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace NovelShelf.Core.Import;

public static partial class TextFileReader
{
    private const int WrappedLineLimit = 100;
    private const int HeadingLimit = 80;
    internal const int PartLength = 40_000;

    public static LocalBook Read(string title, byte[] content)
    {
        var text = Decode(content);
        if (text.Contains('\0'))
            throw new InvalidOperationException("Este arquivo não é um texto.");
        var paragraphs = Paragraphs(text);
        if (paragraphs.Count == 0)
            throw new InvalidOperationException("Este arquivo não tem texto.");
        return new LocalBook(title, Chapters(title, paragraphs));
    }

    internal static List<LocalChapter> Chapters(string title, List<string> paragraphs) =>
        paragraphs.Any(IsHeading) ? SplitByHeading(paragraphs) : SplitByLength(title, paragraphs);

    internal static string Decode(byte[] content)
    {
        try
        {
            using var reader = new StreamReader(new MemoryStream(content), new UTF8Encoding(false, throwOnInvalidBytes: true));
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            var utf8 = Encoding.UTF8.GetString(content);
            var broken = utf8.Count(c => c == '\uFFFD');
            return utf8.Count(c => c > 127) > broken * 2
                ? utf8.TrimStart('\uFEFF')
                : CodePagesEncodingProvider.Instance.GetEncoding(1252)!.GetString(content);
        }
    }

    internal static string XmlSafe(string text) => string.Concat(text.Where(c => char.IsSurrogate(c) || XmlConvert.IsXmlChar(c)));

    private static List<string> Paragraphs(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n')
            .Select(l => XmlSafe(l.Replace('\t', ' ')).Trim())
            .ToList();
        while (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);
        // shortcut: poema com linha em branco entre estrofes também é juntado, separar se alguém importar poesia.
        var wrapped = lines.SkipWhile(l => l.Length == 0).Contains("") && LooksWrapped(lines);

        var paragraphs = new List<string>();
        var open = false;
        foreach (var line in lines)
        {
            if (line.Length == 0)
            {
                open = false;
                continue;
            }
            var heading = IsHeading(line) && (!open || EndsSentence(paragraphs[^1]));
            if (open && !heading)
                paragraphs[^1] += " " + line;
            else
                paragraphs.Add(line);
            open = wrapped && !heading;
        }
        return paragraphs;
    }

    private static bool LooksWrapped(List<string> lines)
    {
        var filled = lines.Where(l => l.Length > 0).ToList();
        var inner = lines.Zip(lines.Skip(1)).Where(p => p.First.Length > 0 && p.Second.Length > 0 && !IsHeading(p.First)).Select(p => p.First).ToList();
        return filled.Count(l => l.Length <= WrappedLineLimit) >= filled.Count * 0.9
            && inner.Count(EndsSentence) * 2 < inner.Count;
    }

    internal static bool EndsSentence(string line) => line.Length > 0 && ".!?…:;\"”»".Contains(line[^1]);

    private static List<LocalChapter> SplitByHeading(List<string> paragraphs)
    {
        var chapters = new List<LocalChapter>();
        var title = "Início";
        var body = new List<string>();
        foreach (var paragraph in paragraphs)
        {
            if (!IsHeading(paragraph))
            {
                body.Add(paragraph);
                continue;
            }
            if (body.Any(p => !IsHeading(p)))
            {
                chapters.Add(Chapter(title, body));
                body = [];
            }
            else if (title != "Início")
            {
                body.Add(title);
            }
            title = paragraph;
        }
        chapters.Add(Chapter(title, body.Count == 0 ? [title] : body));
        return chapters;
    }

    private static List<LocalChapter> SplitByLength(string title, List<string> paragraphs)
    {
        var parts = new List<List<string>> { new() };
        var length = 0;
        foreach (var paragraph in paragraphs)
        {
            if (length > 0 && length + paragraph.Length > PartLength)
            {
                parts.Add([]);
                length = 0;
            }
            parts[^1].Add(paragraph);
            length += paragraph.Length;
        }
        return parts.Count == 1
            ? [Chapter(title, parts[0])]
            : parts.Select((p, i) => Chapter($"Parte {i + 1}", p)).ToList();
    }

    internal static LocalChapter Chapter(string title, IEnumerable<string> paragraphs) =>
        new(title, string.Join('\n', paragraphs.Select(p => $"<p>{Escape(p)}</p>")));

    private static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    internal static bool IsHeading(string line) => line.Length <= HeadingLimit && Heading().IsMatch(line);

    [GeneratedRegex(@"^(?!.*\.{3,}\s*\d+$)(?:(?:cap[íi]tulo|chapter|parte|part)\s+(?:\d+|[ivxlcdm]+)(?:\s*[-–—:.].*)?|(?:cap[íi]tulo|chapter)\s+\d+\s.*[^.,;]|pr[óo]logo|ep[íi]logo|prologue|epilogue)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Heading();
}
