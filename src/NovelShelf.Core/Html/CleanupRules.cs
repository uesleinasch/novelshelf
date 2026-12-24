using System.Text.RegularExpressions;

namespace NovelShelf.Core.Html;

public sealed class CleanupRules
{
    public static readonly CleanupRules None = new([], []);

    private readonly Func<string, bool>[] _matches;

    private CleanupRules(string[] rules, Func<string, bool>[] matches) => (Rules, _matches) = (rules, matches);

    public IReadOnlyList<string> Rules { get; }

    public static CleanupRules Parse(string? text)
    {
        var rules = (text ?? "").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return rules.Length == 0 ? None : new(rules, rules.Select(Matcher).ToArray());
    }

    public int IndexOf(string line) => Array.FindIndex(_matches, matches => matches(line));

    private static Func<string, bool> Matcher(string rule)
    {
        if (rule is not ['/', .. var pattern, '/'] || pattern.Length == 0)
            return line => line.Contains(rule, StringComparison.OrdinalIgnoreCase);
        try
        {
            var regex = new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (regex.IsMatch(""))
                throw new FormatException($"A regra {rule} apagaria qualquer linha.");
            return regex.IsMatch;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException)
        {
            throw new FormatException($"A regra {rule} não é uma expressão regular aceita: {e.Message}", e);
        }
    }
}
