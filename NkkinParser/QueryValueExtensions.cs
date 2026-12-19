using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace NkkinParser;

/// <summary>
/// Scrapy/Parsel-style value queries: a CSS selector that ends in <c>::text</c> or <c>::attr(name)</c>
/// returns strings instead of elements.
/// </summary>
public static class QueryValueExtensions
{
    // Parsed selector texts: the element selector of each comma branch and what to read from its matches.
    private static readonly ConcurrentDictionary<string, Branch[]> _cache = new();
    private const int CacheLimit = 512;

    internal enum Read : byte { TextContent, OwnText, Attribute }

    internal readonly record struct Branch(string? Selector, Read Read, string? Attribute);

    /// <summary>
    /// The values that <paramref name="selector"/> selects under <paramref name="root"/>, in document order:
    /// <list type="bullet">
    /// <item><c>"a::attr(href)"</c>: the <c>href</c> of each matching element (elements without it are skipped).</item>
    /// <item><c>"h1::text"</c>: the text nodes directly inside each match, one value each, as in Scrapy and Parsel.
    /// Use <c>"h1 *::text"</c> for the text of descendants, or no pseudo-element for the whole text.</item>
    /// <item><c>"h1"</c>: each match's whole text (<see cref="Node.TextContent"/>).</item>
    /// </list>
    /// A bare <c>"::text"</c> or <c>"::attr(lang)"</c> reads <paramref name="root"/> itself. In a list such as
    /// <c>"h1::text, h2::text"</c> each branch may have its own pseudo-element; when they all read the same
    /// thing the values come in document order, otherwise branch by branch.
    /// </summary>
    /// <exception cref="ArgumentException">The selector ends in an unknown pseudo-element.</exception>
    public static ImmutableArray<string> QueryValues(this Node root, string selector)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(selector);
        var branches = Parse(selector);
        var values = ImmutableArray.CreateBuilder<string>();

        bool shared = branches.Length > 1 && branches.All(b => b.Selector is not null && b.Read == branches[0].Read && b.Attribute == branches[0].Attribute);
        if (shared)
        {
            string combined = string.Join(", ", branches.Select(b => b.Selector));
            foreach (var element in Matches(root, combined)) Collect(element, branches[0], values);
            return values.DrainToImmutable();
        }

        foreach (var branch in branches)
        {
            if (branch.Selector is null)
            {
                Collect(root, branch, values);
                continue;
            }
            foreach (var element in Matches(root, branch.Selector)) Collect(element, branch, values);
        }
        return values.DrainToImmutable();
    }

    /// <summary>The first value <see cref="QueryValues"/> would return, or null (stops at the first match when it can).</summary>
    public static string? QueryValue(this Node root, string selector)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(selector);
        var branches = Parse(selector);
        // A whole-text query needs only the first match.
        if (branches is [{ Selector: { } only, Read: Read.TextContent }])
            return First(root, only)?.TextContent;
        var all = QueryValues(root, selector);
        return all.Length > 0 ? all[0] : null;
    }

    private static ImmutableArray<Element> Matches(Node root, string selector) => root switch
    {
        Document doc => doc.QuerySelectorAll(selector),
        Element element => element.QuerySelectorAll(selector),
        _ => ImmutableArray<Element>.Empty,
    };

    private static Element? First(Node root, string selector) => root switch
    {
        Document doc => doc.QuerySelector(selector),
        Element element => element.QuerySelector(selector),
        _ => null,
    };

    internal static void Collect(Node node, Branch branch, ImmutableArray<string>.Builder values)
    {
        switch (branch.Read)
        {
            case Read.Attribute:
                if (node is Element e && e.GetAttribute(branch.Attribute!) is { } value) values.Add(value);
                break;
            case Read.OwnText:
                for (var child = node.FirstChild; child is not null; child = child.NextSibling)
                    if (child is Text text) values.Add(text.Data);
                break;
            default:
                values.Add(node.TextContent);
                break;
        }
    }

    internal static Branch[] Parse(string selector)
    {
        if (_cache.TryGetValue(selector, out var cached)) return cached;
        var parts = SplitTopLevel(selector, ',');
        var branches = new Branch[parts.Count];
        for (int i = 0; i < parts.Count; i++) branches[i] = ParseBranch(parts[i].Trim());
        if (_cache.Count >= CacheLimit) _cache.Clear();
        _cache[selector] = branches;
        return branches;
    }

    private static Branch ParseBranch(string branch)
    {
        int pseudo = LastTopLevelPseudoElement(branch);
        if (pseudo < 0) return new Branch(branch, Read.TextContent, null);

        string head = branch[..pseudo].TrimEnd();
        string? element = head.Length == 0 ? null : head;
        var name = branch.AsSpan(pseudo + 2).Trim();
        if (name.Equals("text", StringComparison.OrdinalIgnoreCase)) return new Branch(element, Read.OwnText, null);
        if (name.StartsWith("attr(", StringComparison.OrdinalIgnoreCase) && name.EndsWith(")"))
        {
            var attribute = name[5..^1].Trim().Trim('"').Trim('\'').Trim();
            if (attribute.IsEmpty) throw new ArgumentException($"'{branch}' names no attribute.", nameof(branch));
            return new Branch(element, Read.Attribute, attribute.ToString());
        }
        throw new ArgumentException($"Unknown pseudo-element '::{name}' in '{branch}'; use ::text or ::attr(name).", nameof(branch));
    }

    // The position of the last "::" outside quotes, brackets, parentheses and escapes, or -1.
    private static int LastTopLevelPseudoElement(string s)
    {
        int found = -1, depth = 0;
        char quote = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (quote != '\0')
            {
                if (c == '\\') i++;
                else if (c == quote) quote = '\0';
                continue;
            }
            switch (c)
            {
                case '\\': i++; break;
                case '"' or '\'': quote = c; break;
                case '(' or '[': depth++; break;
                case ')' or ']': depth--; break;
                case ':' when depth == 0 && i + 1 < s.Length && s[i + 1] == ':':
                    found = i;
                    i++;
                    break;
            }
        }
        return found;
    }

    private static List<string> SplitTopLevel(string s, char separator)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        char quote = '\0';
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (quote != '\0')
            {
                if (c == '\\') i++;
                else if (c == quote) quote = '\0';
                continue;
            }
            if (c == '\\') { i++; continue; }
            if (c is '"' or '\'') quote = c;
            else if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (c == separator && depth == 0)
            {
                parts.Add(s[start..i]);
                start = i + 1;
            }
        }
        parts.Add(s[start..]);
        return parts;
    }
}
