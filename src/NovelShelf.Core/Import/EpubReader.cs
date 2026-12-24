using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using AngleSharp.Dom;
using AngleSharp.Html.Parser;
using NovelShelf.Comics;
using NovelShelf.Core.Html;

namespace NovelShelf.Core.Import;

public static partial class EpubReader
{
    private const string NotAnEpub = "Este arquivo não é um EPUB válido.";
    private const int MaxEntries = 20_000;
    private const int MaxTextSize = 50 * 1024 * 1024;
    private const int MaxCoverSize = 50 * 1024 * 1024;
    private const long MaxCoverPixels = 100_000_000;
    private const int MaxImageSize = 50 * 1024 * 1024;
    private const long MaxImagePixels = 40_000_000;
    private const long MaxImagesTotal = 150 * 1024 * 1024;
    private const int MaxDepth = 256;

    private const string BlockSelector =
        "p,h1,h2,h3,h4,h5,h6,blockquote,ul,ol,li,pre,hr,div,section,article,header,footer,main,figure,figcaption," +
        "address,center,dl,dt,dd,details,summary,table,thead,tbody,tfoot,tr,td,th,caption";

    private static readonly HashSet<string> Blocks = new(BlockSelector.Split(','), StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> FontObfuscation =
        ["http://www.idpf.org/2008/embedding", "http://ns.adobe.com/pdf/enc#RC"];

    private sealed record Item(string Id, string Path, string Type, string Properties);

    private sealed record TocEntry(string Path, string Fragment, string Title);

    private sealed class Package(ZipArchive zip)
    {
        private readonly Dictionary<string, ZipArchiveEntry> _entries = zip.Entries
            .GroupBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        private int _textLeft = MaxTextSize;

        public bool Has(string path) => _entries.ContainsKey(path);

        public byte[] Bytes(string path, int limit) => SafeZip.Read(_entries[path], limit);

        private byte[] Text(string path)
        {
            var bytes = Bytes(path, _textLeft);
            _textLeft -= bytes.Length;
            return bytes;
        }

        public XElement? Xml(string path) => Has(path) ? SafeZip.ReadXml(Text(path)) : null;

        public IDocument Html(string path)
        {
            if (!Has(path))
                throw new InvalidOperationException($"Este EPUB está incompleto: falta '{path}'.");
            // XHTML permite <title/> e <script/>; o parser de HTML leria o resto da página como conteúdo deles.
            var doc = new HtmlParser().ParseDocument(SelfClosed().Replace(TextFileReader.Decode(Text(path)), "<$1$2></$1>"));
            EnsureShallow(doc);
            return doc;
        }
    }

    public static LocalBook Read(string fileTitle, string path) => SafeZip.Open(path, NotAnEpub, zip =>
    {
        if (zip.Entries.Count > MaxEntries)
            throw new InvalidOperationException($"Este arquivo tem mais de {MaxEntries} itens.");
        return Read(fileTitle, new Package(zip));
    });

    private static LocalBook Read(string fileTitle, Package package)
    {
        EnsureUnlocked(package);
        var opfPath = package.Xml("META-INF/container.xml")?.Named("rootfile").FirstOrDefault()?.Attribute("full-path")?.Value;
        if (opfPath is null || package.Xml(opfPath) is not { } opf)
            throw new InvalidOperationException(NotAnEpub);

        var items = opf.Named("item")
            .Where(i => i.Attribute("id") is not null && i.Attribute("href") is not null)
            .Select(i => new Item(i.Attribute("id")!.Value, Resolve(opfPath, i.Attribute("href")!.Value).Path,
                i.Attribute("media-type")?.Value ?? "", i.Attribute("properties")?.Value ?? ""))
            .ToList();
        var byId = items.DistinctBy(i => i.Id).ToDictionary(i => i.Id);
        var nav = items.FirstOrDefault(i => i.Properties.Split(' ').Contains("nav"));
        var spine = opf.Named("itemref")
            .Select(r => byId.GetValueOrDefault(r.Attribute("idref")?.Value ?? ""))
            .OfType<Item>().Where(i => i != nav).DistinctBy(i => i.Path).ToList();
        var pages = spine.Where(i => i.Type.Contains("html", StringComparison.OrdinalIgnoreCase)).Select(i => i.Path).ToList();

        var toc = Toc(package, opf, items, byId, nav).Where(t => pages.Contains(t.Path)).ToLookup(t => t.Path);
        // Sumário com uma entrada só juntaria o livro inteiro num capítulo.
        var useToc = pages.Count == 1 || toc.Sum(t => t.Count()) > 1;

        var coverPath = CoverPath(opf, items, byId);
        var skipped = spine.Where(i => i.Type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)).Select(i => i.Path).ToHashSet();
        var images = new Dictionary<string, byte[]>();
        var room = MaxImagesTotal;
        string? Keep(string path)
        {
            var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path)))[..32] + ".jpg";
            if (images.ContainsKey(name))
                return name;
            if (skipped.Contains(path) || Picture(package, path) is not { } jpeg || jpeg.Length > room)
            {
                skipped.Add(path);
                return null;
            }
            room -= jpeg.Length;
            images[name] = jpeg;
            return name;
        }

        var mark = Guid.NewGuid().ToString("N");
        var chapters = new List<LocalChapter>();
        string? pending = null;
        foreach (var page in pages)
        {
            var doc = package.Html(page);
            var pictures = new List<string>();
            foreach (var image in doc.QuerySelectorAll("img[src], image").Reverse().ToList())
            {
                if ((image.GetAttribute("src") ?? image.GetAttribute("href") ?? image.GetAttribute("xlink:href")) is not { } src)
                    continue;
                var path = Resolve(page, src).Path;
                if ((path == coverPath && page == pages[0]) || Keep(path) is not { } name)
                    continue;
                var outer = image.Closest("svg, picture") ?? image;
                outer.Parent!.InsertBefore(doc.CreateTextNode($"{mark}i{pictures.Count}_"), outer.NextSibling);
                pictures.Add(LocalImages.Mark(name, Clean(image.GetAttribute("alt") ?? "")));
            }
            foreach (var (title, html) in Split(doc, useToc ? toc[page].ToList() : [], mark, pictures))
            {
                if (IsEmpty(html))
                {
                    pending = title ?? pending;
                    continue;
                }
                if ((title ?? pending) is { } known)
                    chapters.Add(new LocalChapter(known, html));
                else if (useToc && chapters.Count > 0)
                    chapters[^1] = chapters[^1] with { Html = $"{chapters[^1].Html}\n{html}" };
                else
                    chapters.Add(new LocalChapter(HeadingOf(html) ?? (useToc ? "Início" : $"Parte {chapters.Count + 1}"), html));
                pending = null;
            }
        }
        if (chapters.Count == 0)
            throw new InvalidOperationException(skipped.Count > 0
                ? "Este EPUB só tem imagens, e nenhuma pôde ser lida. Se for quadrinho, importe em CBZ ou PDF."
                : "Este arquivo não tem texto.");

        return new LocalBook(
            Meta(opf, "title").FirstOrDefault() ?? fileTitle,
            chapters.Select(c => c with { Html = WithoutRepeatedTitle(c) }).ToList(),
            string.Join(", ", Meta(opf, "creator").Distinct()) is { Length: > 0 } author ? author : null,
            Meta(opf, "description").Select(d => Collapse(new HtmlParser().ParseDocument(d).Body?.TextContent ?? "")).FirstOrDefault(d => d.Length > 0),
            Meta(opf, "language").Select(l => l.Replace('_', '-')).FirstOrDefault(l => LanguageTag().IsMatch(l)),
            Cover(package, coverPath),
            skipped.Count,
            images);
    }

    private static void EnsureUnlocked(Package package)
    {
        const string path = "META-INF/encryption.xml";
        if (!package.Has(path))
            return;
        var locked = package.Xml(path)?.Named("EncryptedData")
            .Any(d => !FontObfuscation.Contains(d.Named("EncryptionMethod").FirstOrDefault()?.Attribute("Algorithm")?.Value ?? ""));
        if (locked != false)
            throw new InvalidOperationException("Este EPUB tem DRM e não pode ser convertido.");
    }

    private static List<TocEntry> Toc(Package package, XElement opf, List<Item> items, Dictionary<string, Item> byId, Item? nav)
    {
        if (nav is not null && package.Has(nav.Path))
        {
            var navs = package.Html(nav.Path).QuerySelectorAll("nav").ToList();
            var list = navs.FirstOrDefault(n => (n.GetAttribute("epub:type") ?? "").Split(' ').Contains("toc")) ?? navs.FirstOrDefault();
            var links = list?.QuerySelectorAll("a[href]").Select(a => Entry(nav.Path, a.GetAttribute("href")!, a.TextContent)).OfType<TocEntry>().ToList();
            if (links is { Count: > 0 })
                return links;
        }
        var ncx = byId.GetValueOrDefault(opf.Named("spine").FirstOrDefault()?.Attribute("toc")?.Value ?? "")
            ?? items.FirstOrDefault(i => i.Type == "application/x-dtbncx+xml");
        if (ncx is null || package.Xml(ncx.Path) is not { } root)
            return [];
        return root.Named("navPoint").Select(p => p.Elements().FirstOrDefault(e => e.Name.LocalName == "content")?.Attribute("src")?.Value is { } src
            ? Entry(ncx.Path, src, p.Elements().FirstOrDefault(e => e.Name.LocalName == "navLabel")?.Value ?? "")
            : null).OfType<TocEntry>().ToList();
    }

    private static TocEntry? Entry(string from, string href, string title)
    {
        var (path, fragment) = Resolve(from, href);
        title = Clean(title);
        return title.Length == 0 ? null : new TocEntry(path, fragment, title);
    }

    private static (string Path, string Fragment) Resolve(string from, string href)
    {
        var parts = href.Split('#', 2);
        var segments = parts[0].Length == 0 ? from.Split('/').ToList() : from.Split('/')[..^1].ToList();
        foreach (var segment in parts[0].Length == 0 ? [] : Uri.UnescapeDataString(parts[0]).Split('/'))
        {
            if (segment == ".." && segments.Count > 0)
                segments.RemoveAt(segments.Count - 1);
            else if (segment is not (".." or "." or ""))
                segments.Add(segment);
        }
        return (string.Join('/', segments), parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
    }

    private static string? CoverPath(XElement opf, List<Item> items, Dictionary<string, Item> byId)
    {
        var named = opf.Named("meta").FirstOrDefault(m => m.Attribute("name")?.Value == "cover")?.Attribute("content")?.Value;
        var pictures = items.Where(i => i.Type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)).ToList();
        return (pictures.FirstOrDefault(i => i.Properties.Split(' ').Contains("cover-image"))
            ?? pictures.FirstOrDefault(i => i == byId.GetValueOrDefault(named ?? ""))
            ?? pictures.FirstOrDefault(i => i.Id.Contains("cover", StringComparison.OrdinalIgnoreCase)
                || Path.GetFileName(i.Path).Contains("cover", StringComparison.OrdinalIgnoreCase)))?.Path;
    }

    private static byte[]? Cover(Package package, string? path)
    {
        if (path is null || !package.Has(path))
            return null;
        var image = package.Bytes(path, MaxCoverSize);
        return CoverImage.PixelCount(image) is > 0 and <= MaxCoverPixels ? CoverImage.ToJpeg(image) : null;
    }

    private static byte[]? Picture(Package package, string path)
    {
        if (!package.Has(path))
            return null;
        try
        {
            var image = package.Bytes(path, MaxImageSize);
            return CoverImage.PixelCount(image) is > 0 and <= MaxImagePixels
                ? CoverImage.ToJpegWithin(image, KindleProfile.All.Max(p => p.Width), KindleProfile.All.Max(p => p.Height))
                : null;
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException)
        {
            return null;
        }
    }

    private static List<(string? Title, string Html)> Split(IDocument doc, List<TocEntry> entries, string mark, List<string> pictures)
    {
        if (doc.Body is not { } body)
            return [];
        MakeParagraphs(doc, body);
        foreach (var (index, entry) in entries.Index())
        {
            var anchor = entry.Fragment.Length == 0 ? null
                : doc.GetElementById(entry.Fragment) ?? doc.QuerySelectorAll("a[name]").FirstOrDefault(a => a.GetAttribute("name") == entry.Fragment);
            var text = doc.CreateTextNode($"{mark}{index}_");
            if (anchor is not null && anchor != body && body.Contains(anchor))
            {
                var start = StartOf(anchor, body);
                start.Parent!.InsertBefore(text, start);
            }
            else if (index == 0)
            {
                body.InsertBefore(text, body.FirstChild);
            }
        }
        var xhtml = Regex.Replace(TextFileReader.XmlSafe(ChapterHtmlSanitizer.ToXhtml(body)), $@"{mark}i(\d+)_", m => pictures[int.Parse(m.Groups[1].Value)]);
        var parts = Regex.Split(xhtml, $@"{mark}(\d+)_");
        var pieces = new List<(string?, string)> { (null, parts[0].Trim()) };
        for (var i = 1; i < parts.Length; i += 2)
            pieces.Add((entries[int.Parse(parts[i])].Title, parts[i + 1].Trim()));
        return pieces;
    }

    // A marca fica fora de qualquer tag que sai no XHTML, para cada pedaço continuar bem formado.
    private static INode StartOf(IElement anchor, IElement body)
    {
        var start = anchor;
        while (start.ParentElement is { } line && line != body && line.QuerySelector(BlockSelector) is null)
            start = line;

        var top = start;
        for (var e = start; e is not null && e != body; e = e.ParentElement)
            if (ChapterHtmlSanitizer.KeepsOrDrops(e.LocalName))
                top = e;

        while (start != top && start.ParentElement is { } parent)
        {
            var before = parent.ChildNodes.TakeWhile(n => n != start).ToList();
            if (before.All(n => string.IsNullOrWhiteSpace(n.TextContent)))
            {
                start = parent;
                continue;
            }
            var rest = (IElement)parent.Clone(false);
            rest.RemoveAttribute("id");
            rest.Append(parent.ChildNodes.Skip(before.Count).ToArray());
            parent.Parent!.InsertBefore(rest, parent.NextSibling);
            start = rest;
            if (parent == top)
                break;
        }
        return start;
    }

    // O sanitizador descarta aside, div e tabela: sem isto, notas sumiriam e parágrafos feitos com div sairiam colados.
    private static void MakeParagraphs(IDocument doc, IElement body)
    {
        foreach (var aside in body.QuerySelectorAll("aside").ToList())
        {
            var div = doc.CreateElement("div");
            div.Id = aside.Id;
            div.Append(aside.ChildNodes.ToArray());
            aside.Replace(div);
        }
        foreach (var row in body.QuerySelectorAll("tr").ToList())
        {
            var cells = row.Children.ToList();
            if (cells.Any(c => c.QuerySelectorAll(BlockSelector).Length > 1))
                continue;
            foreach (var br in row.QuerySelectorAll("br").ToList())
                br.Replace(doc.CreateTextNode(" "));
            var line = doc.CreateElement("p");
            line.TextContent = string.Join(" | ", cells.Select(c => Collapse(c.TextContent)).Where(t => t.Length > 0));
            foreach (var id in row.QuerySelectorAll("[id]").Select(e => e.Id!).ToList())
            {
                var anchor = doc.CreateElement("a");
                anchor.Id = id;
                line.Prepend(anchor);
            }
            row.TextContent = "";
            row.Append(line);
        }
        foreach (var element in body.QuerySelectorAll("*").Prepend(body).ToList())
            if (element == body || (!ChapterHtmlSanitizer.KeepsOrDrops(element.LocalName) && HasBlocks(element)))
                WrapLooseText(doc, element);
    }

    private static bool HasBlocks(IElement element) => Blocks.Contains(element.LocalName) || element.QuerySelector(BlockSelector) is not null;

    private static void WrapLooseText(IDocument doc, IElement container)
    {
        var run = new List<INode>();
        void Flush()
        {
            if (run.Any(n => !string.IsNullOrWhiteSpace(n.TextContent)))
            {
                var paragraph = doc.CreateElement("p");
                container.InsertBefore(paragraph, run[0]);
                paragraph.Append(run.ToArray());
            }
            run.Clear();
        }
        foreach (var child in container.ChildNodes.ToList())
        {
            if (child is IElement element && HasBlocks(element))
                Flush();
            else
                run.Add(child);
        }
        Flush();
    }

    // O sanitizador é recursivo: um arquivo com milhares de tags aninhadas derrubaria o app por estouro de pilha.
    private static void EnsureShallow(IDocument doc)
    {
        var open = new Stack<(INode Node, int Depth)>([(doc, 0)]);
        while (open.TryPop(out var current))
        {
            if (current.Depth > MaxDepth)
                throw new InvalidOperationException(NotAnEpub);
            foreach (var child in current.Node.ChildNodes)
                open.Push((child, current.Depth + 1));
        }
    }

    private static string? HeadingOf(string html) =>
        Heading().Match(html) is { Success: true } match && PlainText(match.Groups[2].Value) is { Length: > 0 and <= 120 } text ? text : null;

    private static string WithoutRepeatedTitle(LocalChapter chapter)
    {
        var match = Heading().Match(chapter.Html);
        if (!match.Success || match.Index > 0 || match.Value.Contains("<img ") || !PlainText(match.Groups[2].Value).Equals(chapter.Title, StringComparison.OrdinalIgnoreCase))
            return chapter.Html;
        var rest = chapter.Html[match.Length..].TrimStart();
        return IsEmpty(rest) ? chapter.Html : rest;
    }

    private static bool IsEmpty(string html) => PlainText(html).Length == 0 && !html.Contains("<img ");

    private static IEnumerable<string> Meta(XElement opf, string name) =>
        opf.Named("metadata").Take(1).SelectMany(m => m.Named(name)).Select(e => Clean(e.Value)).Where(v => v.Length > 0);

    private static IEnumerable<XElement> Named(this XElement root, string name) => root.Descendants().Where(e => e.Name.LocalName == name);

    private static string Clean(string text) => Collapse(TextFileReader.XmlSafe(text));

    private static string Collapse(string text) => Spaces().Replace(text, " ").Trim();

    private static string PlainText(string html) => Collapse(WebUtility.HtmlDecode(Tag().Replace(html, " ")));

    [GeneratedRegex(@"<(?!(?:area|base|br|col|embed|hr|img|input|link|meta|param|source|track|wbr)\b)([A-Za-z][\w:.-]*)((?:\s[^<>]*)?)/>", RegexOptions.IgnoreCase)]
    private static partial Regex SelfClosed();

    [GeneratedRegex(@"<h([1-6])>(.*?)</h\1>", RegexOptions.Singleline)]
    private static partial Regex Heading();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\A[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*\z")]
    private static partial Regex LanguageTag();
}
