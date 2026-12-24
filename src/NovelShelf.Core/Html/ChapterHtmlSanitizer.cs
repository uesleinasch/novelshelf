using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;

namespace NovelShelf.Core.Html;

public static partial class ChapterHtmlSanitizer
{
    private static readonly HashSet<string> Kept = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "br", "hr", "em", "i", "strong", "b", "u", "s", "sub", "sup", "small",
        "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "ul", "ol", "li", "pre", "code",
    };

    private static readonly HashSet<string> Dropped = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "noscript", "iframe", "object", "embed", "form", "button", "input",
        "select", "textarea", "svg", "img", "picture", "video", "audio", "template", "nav", "aside",
    };

    private static readonly HashSet<string> Void = new(StringComparer.OrdinalIgnoreCase) { "br", "hr" };

    private static readonly HashSet<string> Inline = new(StringComparer.OrdinalIgnoreCase)
        { "em", "i", "strong", "b", "u", "s", "sub", "sup", "small", "code", "img" };

    internal static bool KeepsOrDrops(string tag) => Kept.Contains(tag) || Dropped.Contains(tag);

    public static string ToXhtml(INode container)
    {
        var sb = new StringBuilder();
        foreach (var child in container.ChildNodes)
            Write(child, sb);
        var html = BlockGap().Replace(sb.ToString(), "$1\n");
        return EmptyParagraph().Replace(html, "").Trim();
    }

    // Recebe o XHTML que ToXhtml já limpou, então basta separar tags e texto; o que nenhuma regra pega sai byte a byte igual.
    public static string Clean(string xhtml, CleanupRules rules, int[]? removed = null)
    {
        if (rules.Rules.Count == 0)
            return xhtml;
        var tokens = Tokens().Matches(xhtml).Select(m => m.Value).ToArray();
        var hits = new List<int>();
        var start = 0;
        for (var end = 0; end <= tokens.Length; end++)
        {
            if (end < tokens.Length && (tokens[end][0] != '<' || Inline.Contains(TagName(tokens[end]))))
                continue;
            var texts = Enumerable.Range(start, end - start).Where(i => tokens[i][0] != '<').ToList();
            var line = Spaces().Replace(WebUtility.HtmlDecode(string.Concat(texts.Select(i => tokens[i]))), " ").Trim();
            if (line.Length > 0 && rules.IndexOf(line) is >= 0 and var rule)
            {
                hits.Add(rule);
                foreach (var i in texts)
                    tokens[i] = "";
                if (end < tokens.Length && TagName(tokens[end]) == "br")
                    tokens[end] = "";
                else if (start > 0 && tokens[start - 1].Length > 0 && TagName(tokens[start - 1]) == "br")
                    tokens[start - 1] = "";
            }
            start = end + 1;
        }
        if (hits.Count == 0)
            return xhtml;

        var html = string.Concat(tokens);
        for (var before = ""; before != html;)
            (before, html) = (html, EmptyElement().Replace(html, ""));
        if (!html.Contains("<img ") && string.IsNullOrWhiteSpace(WebUtility.HtmlDecode(AnyTag().Replace(html, ""))))
            return xhtml;
        if (removed is not null)
            foreach (var rule in hits)
                removed[rule]++;
        return html.Trim();
    }

    private static string TagName(string tag) => tag.Trim('<', '/', '>', ' ').Split(' ')[0];

    private static void AppendEscaped(StringBuilder sb, string text)
    {
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '\u00A0': sb.Append("&#160;"); break;
                default: sb.Append(c); break;
            }
        }
    }

    private static void Write(INode node, StringBuilder sb)
    {
        switch (node)
        {
            case IText text:
                AppendEscaped(sb, text.Data);
                return;
            case IElement element when Dropped.Contains(element.LocalName):
                return;
            case IElement element when Kept.Contains(element.LocalName):
                var tag = element.LocalName.ToLowerInvariant();
                if (Void.Contains(tag))
                {
                    sb.Append('<').Append(tag).Append(" />");
                    return;
                }
                sb.Append('<').Append(tag).Append('>');
                foreach (var child in element.ChildNodes)
                    Write(child, sb);
                sb.Append("</").Append(tag).Append('>');
                if (IsBlock(tag))
                    sb.Append('\n');
                return;
            case IElement element:
                foreach (var child in element.ChildNodes)
                    Write(child, sb);
                return;
        }
    }

    private static bool IsBlock(string tag) =>
        tag is "p" or "blockquote" or "ul" or "ol" or "li" or "pre" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6";

    [GeneratedRegex(@"(</(?:p|li|ul|ol|pre|blockquote|h[1-6])>)\s+")]
    private static partial Regex BlockGap();

    [GeneratedRegex("<[^>]*>|[^<]+")]
    private static partial Regex Tokens();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    // Tag de linha só com espaço fica: em "Ele<em> </em>voltou" ela separa as palavras.
    [GeneratedRegex(@"<(p|li|ul|ol|pre|blockquote|h[1-6])>\s*</\1>\n?|<(\w+)></\2>")]
    private static partial Regex EmptyElement();

    [GeneratedRegex(@"<p>(?:\s|&#160;)*</p>\n?")]
    private static partial Regex EmptyParagraph();
}
