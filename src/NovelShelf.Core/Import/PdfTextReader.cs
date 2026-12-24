using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.DocumentLayoutAnalysis;
using UglyToad.PdfPig.DocumentLayoutAnalysis.PageSegmenter;
using UglyToad.PdfPig.DocumentLayoutAnalysis.ReadingOrderDetector;
using UglyToad.PdfPig.DocumentLayoutAnalysis.WordExtractor;
using UglyToad.PdfPig.Exceptions;
using UglyToad.PdfPig.Outline;
using UglyToad.PdfPig.Outline.Destinations;

namespace NovelShelf.Core.Import;

public static partial class PdfTextReader
{
    private const string Unreadable = "O texto deste PDF não pôde ser lido. Importe como páginas.";
    private const int MaxPages = 5_000;
    private const int MaxLetters = 20_000_000;
    private const int MaxPageLetters = 20_000;
    private const int SampledPages = 30;
    private const int TextPageLetters = 200;

    private static readonly HashSet<string> Clitics = new(StringComparer.OrdinalIgnoreCase)
        { "me", "te", "se", "lhe", "lhes", "nos", "vos", "o", "a", "os", "as", "lo", "la", "los", "las", "no", "na", "nas" };

    private sealed class Refused(string message) : InvalidOperationException(message);

    private sealed record Line(int Page, int Block, string Text, double Left, double Right, double Top, double Bottom, double BlockLeft, double BlockRight, double PageHeight)
    {
        public double Height => Top - Bottom;
        public double BlockWidth => BlockRight - BlockLeft;
        public bool IsIndented => Left - BlockLeft > Height * 0.8 && Left - BlockLeft < BlockWidth * 0.4;
        public bool IsShort => Right < BlockRight - BlockWidth * 0.2;
    }

    private sealed record Paragraph(int Page, double Top, string Text);

    private sealed record Mark(int Page, double? Top, string Title);

    public static bool LooksLikeText(string path)
    {
        try
        {
            return Open(path, pdf =>
            {
                var step = Math.Max(1, (int)Math.Ceiling(pdf.NumberOfPages / (double)SampledPages));
                var (text, scanned) = (0, 0);
                for (var number = 1; number <= pdf.NumberOfPages; number += step)
                {
                    switch (IsTextPage(pdf.GetPage(number)))
                    {
                        case true: text++; break;
                        case false: scanned++; break;
                    }
                }
                return text > 0 && text >= (text + scanned) * 0.6;
            });
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // Nulo é página em branco ou com pouco texto, que não diz nada sobre o arquivo.
    private static bool? IsTextPage(Page page)
    {
        if (page.Letters.Count > MaxPageLetters)
            return false;
        // Página escaneada com OCR traz o texto invisível ou escondido atrás da imagem.
        if (page.GetImages().Any(i => i.BoundingBox.Width * i.BoundingBox.Height > page.Width * page.Height * 0.85))
            return false;
        var visible = page.Letters.Where(l => l.RenderingMode != TextRenderingMode.Neither && !string.IsNullOrWhiteSpace(l.Value)).ToList();
        if (visible.Count == 0)
            return page.Letters.Count == 0 && page.NumberOfImages == 0 ? null : false;
        if (visible.Count(l => l.Value.Any(IsUnmapped)) >= visible.Count * 0.1)
            return false;
        return visible.Count >= TextPageLetters ? true : null;
    }

    private static bool IsUnmapped(char c) => c == '\uFFFD' || char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.PrivateUse;

    public static LocalBook Read(string title, string path)
    {
        var (lines, marks, images) = Open(path, pdf =>
        {
            if (pdf.NumberOfPages > MaxPages)
                throw new Refused($"Este PDF tem mais de {MaxPages} páginas.");
            var lines = new List<Line>();
            var (letters, images) = (0, 0);
            foreach (var page in pdf.GetPages())
            {
                if (page.Letters.Count > MaxPageLetters || (letters += page.Letters.Count) > MaxLetters)
                    throw new Refused("Este PDF tem texto demais para um livro só.");
                images += page.NumberOfImages;
                lines.AddRange(LinesOf(page));
            }
            return (lines, MarksOf(pdf), images);
        });

        var paragraphs = Paragraphs(WithoutRunningTitles(lines), marks.Select(m => (m.Page, Squash(m.Title))).ToHashSet());
        if (paragraphs.Count == 0)
            throw new InvalidOperationException("Este PDF não tem texto. Importe como páginas.");
        return new LocalBook(title, SplitByMarks(paragraphs, marks) ?? TextFileReader.Chapters(title, paragraphs.Select(p => p.Text).ToList()), SkippedImages: images);
    }

    private static T Open<T>(string path, Func<PdfDocument, T> read)
    {
        try
        {
            using var pdf = PdfDocument.Open(path, new ParsingOptions { SkipMissingFonts = true });
            return read(pdf);
        }
        catch (PdfDocumentEncryptedException e)
        {
            throw new InvalidOperationException("Este PDF tem senha. Salve uma cópia sem senha e importe de novo.", e);
        }
        // O PdfPig lança exceções de vários tipos quando o arquivo é malformado.
        catch (Exception e) when (e is not (Refused or IOException or UnauthorizedAccessException))
        {
            throw new InvalidOperationException(Unreadable, e);
        }
    }

    private static IEnumerable<Line> LinesOf(Page page)
    {
        var words = NearestNeighbourWordExtractor.Instance.GetWords(DuplicateOverlappingTextProcessor.Get(page.Letters)).Where(w => !string.IsNullOrWhiteSpace(w.Text)).ToList();
        if (words.Count == 0)
            return [];
        var blocks = UnsupervisedReadingOrderDetector.Instance.Get(DocstrumBoundingBoxes.Instance.GetBlocks(words)).ToList();
        return blocks.SelectMany((block, index) => block.TextLines.Select(line => new Line(page.Number, index, Clean(line.Text),
            line.BoundingBox.Left, line.BoundingBox.Right, line.BoundingBox.Top, line.BoundingBox.Bottom,
            block.BoundingBox.Left, block.BoundingBox.Right, page.Height))).Where(l => l.Text.Length > 0);
    }

    private static string Clean(string text) =>
        Spaces().Replace(TextFileReader.XmlSafe(Ligatures().Replace(text, m => m.Value.Normalize(System.Text.NormalizationForm.FormKC))), " ").Trim();

    private static List<Mark> MarksOf(PdfDocument pdf)
    {
        if (!pdf.TryGetBookmarks(out var bookmarks))
            return [];
        var roots = bookmarks.Roots;
        while (roots is [{ Children.Count: > 0 } only])
            roots = only.Children;
        return roots.SelectMany(r => r.Children.Prepend(r)).OfType<DocumentBookmarkNode>()
            .Select(b => new Mark(b.PageNumber, b.Destination?.Coordinates.Top, Clean(b.Title))).Where(m => m.Title.Length > 0).ToList();
    }

    // Só sai o que está afastado do texto e se repete no mesmo lugar em páginas vizinhas; o número conta como igual quando anda junto com a página.
    private static List<Line> WithoutRunningTitles(List<Line> lines)
    {
        var repeated = new HashSet<Line>(ReferenceEqualityComparer.Instance);
        var pitches = lines.Zip(lines.Skip(1)).Where(p => p.First.Page == p.Second.Page && p.First.Block == p.Second.Block)
            .Select(p => p.First.Bottom - p.Second.Bottom).Where(d => d > 0).Order().ToList();
        var edges = lines.GroupBy(l => l.Page).SelectMany(page =>
        {
            var sorted = page.OrderByDescending(l => l.Bottom).ToList();
            bool IsGap(int i) => i >= 0 && i + 1 < sorted.Count
                && sorted[i].Bottom - sorted[i + 1].Bottom > 1.5 * (pitches.Count > 0 ? pitches[pitches.Count / 2] : sorted[i].Height * 1.2);
            var head = Enumerable.Range(1, 3).LastOrDefault(n => IsGap(n - 1));
            var foot = Enumerable.Range(1, 3).LastOrDefault(n => IsGap(sorted.Count - n - 1));
            return sorted.Take(head).Where(l => l.Bottom > l.PageHeight * 0.85).Concat(sorted.TakeLast(foot).Where(l => l.Top < l.PageHeight * 0.15)).Distinct();
        }).ToList();
        foreach (var group in edges.SelectMany(l => Shapes(l).Select(shape => (Shape: shape, Line: l))).GroupBy(e => e.Shape))
        {
            var run = new List<Line>();
            foreach (var line in group.Select(e => e.Line).Append(null))
            {
                if (line is not null && (run.Count == 0 || (line.Page - run[^1].Page <= 3 && Math.Abs(line.Top - run[^1].Top) < 6)))
                {
                    run.Add(line);
                    continue;
                }
                if (run.Select(l => l.Page).Distinct().Count() >= 3)
                    repeated.UnionWith(!TextFileReader.IsHeading(run[0].Text) ? run
                        : run.Select(l => HeadingName().Match(l.Text).Value).Distinct().Count() == 1 ? run.Skip(1) : []);
                run = line is null ? [] : [line];
            }
        }
        return lines.Where(l => !repeated.Contains(l)).ToList();
    }

    private static IEnumerable<string> Shapes(Line line) =>
        PageNumber().Matches(line.Text).Select(m => m.Groups["n"])
            .Select(n => $"{line.Text[..n.Index]}\0{int.Parse(n.Value) - line.Page}\0{line.Text[(n.Index + n.Length)..]}")
            .Concat(RomanNumber().IsMatch(line.Text) ? [$"\0{Roman(line.Text) - line.Page}\0romano"] : [])
            .Append(line.Text);

    private static int Roman(string text)
    {
        var values = text.ToLowerInvariant().Select(c => c switch { 'i' => 1, 'v' => 5, 'x' => 10, 'l' => 50, _ => 100 }).ToList();
        return values.Select((v, i) => i + 1 < values.Count && v < values[i + 1] ? -v : v).Sum();
    }

    private static List<Paragraph> Paragraphs(List<Line> lines, HashSet<(int Page, string Title)> titles)
    {
        bool IsTitle(Line line) => titles.Contains((line.Page, Squash(line.Text)));
        var vocabulary = lines.SelectMany(l => WordsIn().Matches(l.Text)).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var paragraphs = new List<Paragraph>();
        Line? previous = null;
        foreach (var line in lines)
        {
            if (previous is not null && !IsTitle(previous) && !IsTitle(line) && Continues(previous, line, paragraphs[^1].Text))
                paragraphs[^1] = paragraphs[^1] with { Text = Join(paragraphs[^1].Text, line.Text, vocabulary) };
            else
                paragraphs.Add(new Paragraph(line.Page, line.Top, line.Text));
            previous = line;
        }
        return paragraphs;
    }

    private static bool Continues(Line previous, Line line, string text)
    {
        if (TextFileReader.IsHeading(previous.Text) && previous.Text == text || Bullet().IsMatch(line.Text))
            return false;
        var ended = TextFileReader.EndsSentence(text);
        if (previous.Page != line.Page || previous.Block != line.Block)
            return !ended && char.IsLower(line.Text[0]);
        if (ended && (previous.IsShort || line.Text[0] is '—' or '–' || TextFileReader.IsHeading(line.Text)))
            return false;
        return !line.IsIndented || (previous.IsIndented && !previous.IsShort);
    }

    private static string Join(string text, string next, HashSet<string> vocabulary)
    {
        if (text[^1] == '\u00AD')
            return text[..^1] + next;
        if (LastPart().Match(text) is not { Success: true } last || FirstPart().Match(next) is not { Success: true } first)
            return $"{text} {next}";
        var whole = last.Groups[1].Value + first.Value;
        var keep = !vocabulary.Contains(whole) && (vocabulary.Contains($"{last.Groups[1].Value}-{first.Value}") 
            || (Clitics.Contains(first.Value) && (vocabulary.Contains(last.Groups[1].Value) || "áâêéíôó".Contains(char.ToLowerInvariant(last.Groups[1].Value[^1])))));
        return (keep ? text : text[..^1]) + next;
    }

    private static List<LocalChapter>? SplitByMarks(List<Paragraph> paragraphs, List<Mark> marks)
    {
        var starts = marks.Select(m => (Index: StartOf(paragraphs, m), m.Title)).Where(s => s.Index >= 0)
            .GroupBy(s => s.Index).Select(g => g.Last()).OrderBy(s => s.Index).ToList();
        if (starts.Count < 2)
            return null;
        var chapters = new List<LocalChapter>();
        var waiting = paragraphs.Take(starts[0].Index).Select(p => p.Text).ToList();
        if (waiting.Count > 0)
            chapters.Add(TextFileReader.Chapter("Início", waiting));
        waiting = [];
        foreach (var (i, (index, title)) in starts.Index())
        {
            var body = paragraphs[index..(i + 1 < starts.Count ? starts[i + 1].Index : paragraphs.Count)].Select(p => p.Text).ToList();
            if (body is [var only] && i + 1 < starts.Count && SameText(only, title))
            {
                waiting.Add(only);
                continue;
            }
            if (body.Count > 1 && SameText(body[0], title))
                body.RemoveAt(0);
            chapters.Add(TextFileReader.Chapter(title, waiting.Concat(body)));
            waiting = [];
        }
        return chapters;
    }

    private static int StartOf(List<Paragraph> paragraphs, Mark mark)
    {
        var named = paragraphs.FindIndex(p => p.Page == mark.Page && SameText(p.Text, mark.Title));
        return named >= 0 ? named
            : paragraphs.FindIndex(p => p.Page > mark.Page || (p.Page == mark.Page && (mark.Top is not { } top || p.Top <= top + 5)));
    }

    private static string Squash(string text) => Spaces().Replace(text, "").ToLowerInvariant();

    private static bool SameText(string a, string b) => Squash(a) == Squash(b);

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"[\uFB00-\uFB06]")]
    private static partial Regex Ligatures();

    // O número da página abre ou fecha a linha, ou vem antes do total ("Página 3 de 90").
    [GeneratedRegex(@"^\W*(?<n>[0-9]{1,5})(?!\d)|(?<!\d)(?<n>[0-9]{1,5})(?=(?:\s*(?:de|of|/)\s*\d+)?[\s\-–—|\])]*$)")]
    private static partial Regex PageNumber();

    [GeneratedRegex(@"^(?:[ivxlc]{1,8}|[IVXLC]{1,8})$")]
    private static partial Regex RomanNumber();

    [GeneratedRegex(@"^\w+(?:\s+\w+)?")]
    private static partial Regex HeadingName();

    [GeneratedRegex(@"\p{L}+(?:-\p{L}+)*(?!-?\p{L}|-$)")]
    private static partial Regex WordsIn();

    [GeneratedRegex(@"(\p{L}+)[-\u2010]$")]
    private static partial Regex LastPart();

    [GeneratedRegex(@"^\p{Ll}+")]
    private static partial Regex FirstPart();

    [GeneratedRegex(@"^[•▪◦‣●■]")]
    private static partial Regex Bullet();
}
