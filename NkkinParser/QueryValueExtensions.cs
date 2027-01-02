using System.Collections.Immutable;

namespace NkkinParser;

/// <summary>
/// Scrapy/Parsel-style value queries: a CSS selector that ends in <c>::text</c> or <c>::attr(name)</c>
/// returns strings instead of elements.
/// </summary>
public static class QueryValueExtensions
{
    // Parsed selector texts: the element selector of each comma branch and what to read from its matches.
    private static readonly BoundedCache<Branch[]> _cache = new(512);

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

        if (CanShareSelector(branches))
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

        if (CanShareSelector(branches))
        {
            string combined = string.Join(", ", branches.Select(b => b.Selector));
            return FindFirstValue(root, combined, branches[0]);
        }

        foreach (var branch in branches)
        {
            if (branch.Selector is null)
            {
                if (TryGetFirstValue(root, branch, out var own)) return own;
                continue;
            }
            if (FindFirstValue(root, branch.Selector, branch) is { } found) return found;
        }
        return null;
    }

    private static bool CanShareSelector(Branch[] branches)
    {
        if (branches.Length <= 1 || branches[0].Selector is null) return false;
        var first = branches[0];
        for (int i = 1; i < branches.Length; i++)
        {
            if (branches[i].Selector is null ||
                branches[i].Read != first.Read ||
                !string.Equals(branches[i].Attribute, first.Attribute, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static string? FindFirstValue(Node root, string selector, Branch branch)
    {
        if (branch.Read == Read.TextContent)
            return First(root, selector)?.TextContent;

        Element? start;
        Element? scope;
        if (root is Document doc)
        {
            start = doc.DocumentElement;
            scope = null;
        }
        else if (root is Element el)
        {
            start = el;
            scope = el;
        }
        else
        {
            return null;
        }

        if (start is null) return null;
        var compiled = DocumentExtensions.Compile(selector);
        var state = compiled.CreateMatchState(start);
        Element? node = start;
        while (node is not null)
        {
            if (!ReferenceEquals(node, scope) && compiled.MatchesWithScope(node, scope, state) &&
                TryGetFirstValue(node, branch, out var value))
            {
                return value;
            }

            Element? next = !ReferenceEquals(node, start) && node.IsTemplate ? null : FirstElementChild(node);
            while (next is null && node is not null && !ReferenceEquals(node, start))
            {
                next = NextElementSibling(node);
                if (next is null) node = node.Parent as Element;
            }
            node = next;
        }
        return null;
    }

    private static Element? FirstElementChild(Element element)
    {
        for (var c = element.FirstChild; c is not null; c = c.NextSibling)
            if (c is Element e) return e;
        return null;
    }

    private static Element? NextElementSibling(Element element)
    {
        for (var c = element.NextSibling; c is not null; c = c.NextSibling)
            if (c is Element e) return e;
        return null;
    }

    private static bool TryGetFirstValue(Node node, Branch branch, out string value)
    {
        switch (branch.Read)
        {
            case Read.Attribute:
                if (node is Element e && e.GetAttribute(branch.Attribute!) is { } attrVal)
                {
                    value = attrVal;
                    return true;
                }
                value = string.Empty;
                return false;
            case Read.OwnText:
                for (var child = node.FirstChild; child is not null; child = child.NextSibling)
                {
                    if (child is Text text)
                    {
                        value = text.Data;
                        return true;
                    }
                }
                value = string.Empty;
                return false;
            default:
                value = node.TextContent;
                return true;
        }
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

    internal static Branch[] Parse(string selector) => _cache.GetOrAdd(selector, static s =>
    {
        var parts = SplitTopLevel(s, ',');
        var branches = new Branch[parts.Count];
        for (int i = 0; i < parts.Count; i++) branches[i] = ParseBranch(parts[i].Trim());
        return branches;
    });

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
            var attribute = name[5..^1].Trim();
            if (attribute.Length >= 2 && attribute[0] is '"' or '\'' && attribute[^1] == attribute[0])
                attribute = attribute[1..^1].Trim();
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
                case ')' or ']': if (depth > 0) depth--; break;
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
            else if (c is ')' or ']') { if (depth > 0) depth--; }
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
