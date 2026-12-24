using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using Mammoth;
using NovelShelf.Core.Html;

namespace NovelShelf.Core.Import;

public static class DocxReader
{
    private const string NotADocx = "Este arquivo não é um DOCX válido.";
    private const int MaxEntries = 20_000;
    private const int MaxTextSize = 50 * 1024 * 1024;
    private const int MaxDepth = 256;
    private const int MaxTitle = 120;
    private const int MaxName = 260;
    private const string ContentTypes = "[Content_Types].xml";
    private const string NoteLinks = "a[href^='#footnote-'], a[href^='#endnote-']";

    // O sumário do Word só tem números de página, que não valem no Kindle; o livro gerado tem o próprio sumário.
    private const string StyleMap = """
        p[style-name^='toc '] => !
        p[style-name='TOC Heading'] => !
        """;

    private static readonly XNamespace Word = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace Math = "http://schemas.openxmlformats.org/officeDocument/2006/math";
    private static readonly string[] Unknown = ["fldSimple", "oMath", "bdo", "dir", "ruby", "rubyBase", "hyperlink"];
    private static readonly string[] Rewritten = [.. Unknown, "instrText", "footnoteReference", "endnoteReference"];

    public static LocalBook Read(string fileTitle, string path)
    {
        if (IsOldOrLocked(path))
            throw new InvalidOperationException("Este arquivo é um documento antigo do Word (.doc) ou tem senha. Abra no Word, salve como DOCX sem senha e importe de novo.");
        return SafeZip.Open(path, NotADocx, zip => Read(fileTitle, zip));
    }

    private static bool IsOldOrLocked(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> start = stackalloc byte[4];
        return stream.ReadAtLeast(start, start.Length, throwOnEndOfStream: false) == start.Length && start.SequenceEqual((ReadOnlySpan<byte>)[0xD0, 0xCF, 0x11, 0xE0]);
    }

    private static LocalBook Read(string fileTitle, ZipArchive zip)
    {
        if (zip.Entries.Count > MaxEntries)
            throw new InvalidOperationException($"Este arquivo tem mais de {MaxEntries} itens.");
        var parts = zip.Entries.Where(e => e.Name.Length > 0 && e.FullName.Length <= MaxName).DistinctBy(e => e.FullName).ToDictionary(e => e.FullName);

        var mark = Guid.NewGuid().ToString("N");
        var converted = Convert(parts.Values);
        var images = new BookImages { Skipped = converted.Warnings.Where(w => w.StartsWith("Image of type (unknown)") || w.StartsWith("Could not find image")).ToHashSet() };
        var pictures = new List<string>();
        var doc = new HtmlParser().ParseDocument(converted.Value);
        EpubReader.EnsureShallow(doc, NotADocx);
        foreach (var image in doc.QuerySelectorAll("img").ToList())
        {
            var source = image.GetAttribute("src") is { Length: > 0 } src ? src : $"sem arquivo {images.Skipped.Count}";
            if (images.Keep(source, () => parts.TryGetValue(source, out var entry) ? SafeZip.Read(entry, BookImages.MaxSize) : null) is { } name)
            {
                image.Before(doc.CreateTextNode($"{mark}i{pictures.Count}_"));
                pictures.Add(LocalImages.Mark(name, EpubReader.Clean(image.GetAttribute("alt") ?? "")));
            }
            image.Remove();
        }

        var core = parts.TryGetValue("docProps/core.xml", out var properties) ? SafeZip.ReadXml(SafeZip.Read(properties, MaxTextSize)) : null;
        string? Meta(string name) => core?.Descendants().Where(e => e.Name.LocalName == name).Select(e => EpubReader.Clean(e.Value)).FirstOrDefault(v => v.Length > 0);
        var title = Meta("title") ?? fileTitle;

        var notes = doc.QuerySelectorAll("li[id^='footnote-'], li[id^='endnote-']").DistinctBy(n => n.Id).ToDictionary(n => n.Id!);
        foreach (var list in notes.Values.Select(n => n.ParentElement!).Distinct().ToList())
            list.Remove();

        var groups = Split(title, doc.Body!.ChildNodes.ToList(), mark)
            .Select(g =>
            {
                var chapter = doc.CreateElement("div");
                chapter.Append(g.Body.ToArray());
                foreach (var link in chapter.QuerySelectorAll(NoteLinks).ToList())
                    if (notes.Remove(link.GetAttribute("href")![1..], out var note))
                        AppendNote(doc, chapter, note, link.TextContent);
                return (g.Title, Chapter: chapter);
            }).ToList();
        foreach (var note in notes.Values)
            AppendNote(doc, groups[^1].Chapter, note, "[*]");

        var chapters = new List<LocalChapter>();
        foreach (var (name, chapter) in groups)
        {
            EpubReader.MakeParagraphs(doc, chapter);
            var html = Regex.Replace(TextFileReader.XmlSafe(ChapterHtmlSanitizer.ToXhtml(chapter)), $@"{mark}i(\d+)_", m => pictures[int.Parse(m.Groups[1].Value)]);
            if (!EpubReader.IsEmpty(html))
                chapters.Add(new LocalChapter(name, html));
        }
        if (chapters.Count == 0)
            throw new InvalidOperationException(images.Skipped.Count > 0 ? "Este DOCX só tem imagens, e nenhuma pôde ser lida." : "Este arquivo não tem texto.");
        return new LocalBook(title, chapters, Meta("creator"), SkippedImages: images.Skipped.Count, Images: images.Kept);
    }

    // O Mammoth lê tudo sem limite: ele recebe uma cópia com o texto já medido e, no lugar de cada imagem, só o nome dela.
    private static IResult<string> Convert(IReadOnlyCollection<ZipArchiveEntry> parts)
    {
        using var copy = new MemoryStream();
        using (var output = new ZipArchive(copy, ZipArchiveMode.Create, leaveOpen: true))
        {
            var left = MaxTextSize;
            foreach (var part in parts.Where(p => p.FullName is not (ContentTypes or "mammoth/style-map")))
            {
                var content = Encoding.UTF8.GetBytes(part.FullName);
                if (Path.GetExtension(part.FullName).ToLowerInvariant() is ".xml" or ".rels")
                {
                    content = SafeZip.Read(part, left);
                    left -= content.Length;
                    EnsureShallow(content);
                    content = KeepText(content);
                }
                Add(output, part.FullName, content);
            }
            // O Mammoth some, sem avisar, com a imagem cuja extensão não está nesta lista.
            XNamespace types = "http://schemas.openxmlformats.org/package/2006/content-types";
            Add(output, ContentTypes, Encoding.UTF8.GetBytes(new XElement(types + "Types", parts.Select(p => Path.GetExtension(p.FullName).TrimStart('.').ToLowerInvariant())
                .Where(e => e.Length > 0 && e.All(char.IsAsciiLetterOrDigit)).Distinct()
                .Select(e => new XElement(types + "Default", new XAttribute("Extension", e), new XAttribute("ContentType", "image/png")))).ToString()));
        }
        copy.Position = 0;
        try
        {
            return new DocumentConverter().DisableEmbeddedStyleMap().AddStyleMap(StyleMap)
                .ImageConverter(image => new Dictionary<string, string> { ["src"] = NameOf(image) })
                .ConvertToHtml(copy);
        }
        catch (Exception e)
        {
            throw new InvalidOperationException(NotADocx, e);
        }
    }

    private static void Add(ZipArchive zip, string name, byte[] content)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.NoCompression).Open();
        stream.Write(content);
    }

    // O Mammoth descarta com o texto dentro as tags que não conhece: campo simples, equação, texto com direção e anotação ruby.
    // Ele também repete a nota inteira a cada chamada e o endereço a cada link: um arquivo pequeno viraria gigabytes.
    private static byte[] KeepText(byte[] xml)
    {
        if (!Rewritten.Any(name => xml.AsSpan().IndexOf(Encoding.UTF8.GetBytes(name)) >= 0) || SafeZip.ReadXml(xml) is not { } root)
            return xml;
        var cited = new HashSet<(string, string?)>();
        root.Descendants().Where(e => e.Name == Word + "instrText"
            || (e.Name.Namespace == Word && e.Name.LocalName is "footnoteReference" or "endnoteReference" && !cited.Add((e.Name.LocalName, e.Attribute(Word + "id")?.Value)))).Remove();
        foreach (var element in root.Descendants().Where(e => e.Name.Namespace == Math).ToList())
            SpellMath(element);
        foreach (var element in root.DescendantsAndSelf())
        {
            if (element.Name.Namespace == Math)
                element.Name = Word + (element.Name.LocalName is "r" or "t" ? element.Name.LocalName : "smartTag");
            else if (element.Name.Namespace == Word && Unknown.Contains(element.Name.LocalName))
                element.Name = Word + "smartTag";
        }
        return Encoding.UTF8.GetBytes(root.ToString(SaveOptions.DisableFormatting));
    }

    // Sem o desenho da fórmula, 1/2 viraria 12 e x² viraria x2.
    private static void SpellMath(XElement element)
    {
        if (element.Parent is not { } parent)
            return;
        string Setting(string name, string usual) =>
            element.Element(Math + (element.Name.LocalName + "Pr"))?.Element(Math + name)?.Attribute(Math + "val")?.Value ?? usual;
        var text = element.Value.Trim();
        var (open, close) = text.Length > 1 ? ("(", ")") : ("", "");
        (open, close) = element.Name.LocalName switch
        {
            "num" => (open, close),
            "den" => ("/" + open, close),
            "sup" when text.Length > 0 => ("^" + open, close),
            "sub" when text.Length > 0 => ("_" + open, close),
            "e" when parent.Name == Math + "rad" => ("√" + open, close),
            "e" when element.PreviousNode is XElement { Name: var before } && before == element.Name => (" ", ""),
            "d" => (Setting("begChr", "("), Setting("endChr", ")")),
            "nary" => (Setting("chr", "∫"), ""),
            _ => ("", ""),
        };
        static XElement Run(string text) => new(Math + "r", new XElement(Math + "t", text));
        if (open.Length > 0)
            element.AddFirst(Run(open));
        if (close.Length > 0)
            element.Add(Run(close));
    }

    private static string NameOf(IImage image)
    {
        try
        {
            using var reader = new StreamReader(image.GetStream());
            return reader.ReadToEnd();
        }
        catch (Exception)
        {
            return "";
        }
    }

    // O Mammoth é recursivo: XML com milhares de tags aninhadas derrubaria o app por estouro de pilha.
    private static void EnsureShallow(byte[] xml)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            while (reader.Read())
                if (reader.Depth > MaxDepth)
                    throw new InvalidOperationException(NotADocx);
        }
        catch (XmlException e)
        {
            throw new InvalidOperationException(NotADocx, e);
        }
    }

    private static void AppendNote(IDocument doc, IElement chapter, IElement note, string label)
    {
        foreach (var back in note.QuerySelectorAll("a[href^='#footnote-ref-'], a[href^='#endnote-ref-']").ToList())
            back.Remove();
        if (note.FirstElementChild is not { LocalName: "p" } first)
        {
            first = doc.CreateElement("p");
            note.Prepend(first);
        }
        first.Prepend(doc.CreateTextNode(label + " "));
        chapter.Append(note.ChildNodes.ToArray());
    }

    private static List<(string Title, List<INode> Body)> Split(string title, List<INode> blocks, string mark)
    {
        var levels = blocks.Select(b => Level(b, mark)).Where(l => l > 0).ToList();
        // Um título sozinho no nível mais alto é o nome do livro; os capítulos estão no primeiro nível que se repete.
        var level = levels.GroupBy(l => l).Where(g => g.Count() > 1).Select(g => g.Key).DefaultIfEmpty(levels.DefaultIfEmpty(0).Max()).Min();
        var styled = levels.Count(l => l <= level) > 1;
        bool Starts(INode block) => (Level(block, mark) is > 0 and var own && own <= level)
            || (!styled && block is IElement { LocalName: "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" } && TextFileReader.IsHeading(TitleOf(block, mark)));

        if (!blocks.Any(Starts))
            return SplitByLength(title, blocks);

        var chapters = new List<(string, List<INode>)>();
        var name = "Início";
        INode? heading = null;
        var body = new List<INode>();
        var hasText = false;
        foreach (var block in blocks)
        {
            if (!Starts(block))
            {
                body.Add(block);
                hasText |= !string.IsNullOrWhiteSpace(block.TextContent);
                continue;
            }
            if (hasText)
            {
                chapters.Add((name, body));
                body = [];
                hasText = false;
            }
            else if (heading is not null)
            {
                body.Add(heading);
            }
            name = TitleOf(block, mark);
            heading = block;
            if (block.TextContent.Contains(mark) || ((IElement)block).QuerySelector(NoteLinks) is not null)
            {
                body.Add(block);
                heading = null;
            }
        }
        if (!hasText && heading is not null)
            body.Add(heading);
        chapters.Add((name, body));
        return chapters;
    }

    private static List<(string Title, List<INode> Body)> SplitByLength(string title, List<INode> blocks)
    {
        var parts = new List<List<INode>> { new() };
        var length = 0;
        foreach (var block in blocks)
        {
            var size = block.TextContent.Length;
            if (length > 0 && length + size > TextFileReader.PartLength)
            {
                parts.Add([]);
                length = 0;
            }
            parts[^1].Add(block);
            length += size;
        }
        return parts.Count == 1 ? [(title, parts[0])] : parts.Select((p, i) => ($"Parte {i + 1}", p)).ToList();
    }

    private static int Level(INode block, string mark) =>
        block is IElement { LocalName: ['h', >= '1' and <= '6' and var digit] } && TitleOf(block, mark).Length is > 0 and <= MaxTitle ? digit - '0' : 0;

    private static string TitleOf(INode block, string mark)
    {
        var copy = (IElement)block.Clone();
        foreach (var extra in copy.QuerySelectorAll("sup, br").Where(e => e.LocalName == "br" || e.QuerySelector(NoteLinks) is not null).ToList())
            extra.Replace(copy.Owner!.CreateTextNode(extra.LocalName == "br" ? " " : ""));
        return EpubReader.Clean(Regex.Replace(copy.TextContent, $@"{mark}i\d+_", " "));
    }
}
