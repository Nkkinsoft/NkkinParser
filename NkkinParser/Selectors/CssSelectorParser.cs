namespace NkkinParser.Selectors;

/// <summary>Parses CSS selector text into <see cref="Selector"/> chains.</summary>
public sealed class CssSelectorParser
{
    private const int MaxNestingDepth = 64;

    // Splits a selector list (comma-separated selectors, e.g. "a[href], div, #search") into
    // independent chains, respecting commas inside [...] / (...) / quoted strings.
    /// <summary>Parses a comma-separated selector list into one chain per branch.</summary>
    public static Selector[] ParseList(ReadOnlySpan<char> selector) => ParseList(selector, 0);

    private static Selector[] ParseList(ReadOnlySpan<char> selector, int nestingDepth, bool forgiving = false)
    {
        if (nestingDepth > MaxNestingDepth) return Array.Empty<Selector>();
        selector = selector.Trim();
        if (selector.IsEmpty) return Array.Empty<Selector>();

        var results = new List<Selector>();
        int start = 0;
        int bracketDepth = 0;
        int parenDepth = 0;
        char inQuote = '\0';

        for (int i = 0; i < selector.Length; i++)
        {
            char c = selector[i];
            if (inQuote != '\0')
            {
                if (c == '\\') { i = SkipEscape(selector, i) - 1; continue; }
                if (c == inQuote) inQuote = '\0';
                continue;
            }

            if (c == '\\') { i = SkipEscape(selector, i) - 1; continue; } // an escaped character is never a delimiter

            switch (c)
            {
                case '\'':
                case '\"':
                    inQuote = c;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    if (bracketDepth == 0) return Array.Empty<Selector>();
                    bracketDepth--;
                    break;
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    if (parenDepth == 0) return Array.Empty<Selector>();
                    parenDepth--;
                    break;
                case ',' when bracketDepth == 0 && parenDepth == 0:
                    if (!AddChain(results, selector.Slice(start, i - start), nestingDepth, forgiving)) return Array.Empty<Selector>();
                    start = i + 1;
                    break;
            }
        }

        if (inQuote != '\0' || bracketDepth != 0 || parenDepth != 0 ||
            !AddChain(results, selector.Slice(start), nestingDepth, forgiving))
            return Array.Empty<Selector>();
        return results.ToArray();

        static bool AddChain(List<Selector> results, ReadOnlySpan<char> part, int depth, bool forgiving)
        {
            var chain = ParseChain(part, depth);
            if (chain is null) return forgiving;
            results.Add(chain);
            return true;
        }
    }

    /// <summary>Parses one selector (no top-level commas) into a chain, or null if it is empty or invalid.</summary>
    public static Selector? ParseChain(ReadOnlySpan<char> selector) => ParseChain(selector, 0);

    private static Selector? ParseChain(ReadOnlySpan<char> selector, int nestingDepth)
    {
        if (nestingDepth > MaxNestingDepth) return null;
        selector = selector.Trim();
        if (selector.IsEmpty) return null;

        Selector? current = null;

        int i = 0;
        while (i < selector.Length)
        {
            // Parse compound selector
            int start = i;
            Combinator combinator = Combinator.Descendant;

            // Handle combinators
            if (i > 0)
            {
                char c = selector[i];
                if (c == '>' || c == '+' || c == '~')
                {
                    combinator = c switch
                    {
                        '>' => Combinator.Child,
                        '+' => Combinator.NextSibling,
                        '~' => Combinator.SubsequentSibling,
                        _ => Combinator.Descendant
                    };
                    i++;
                    while (i < selector.Length && char.IsWhiteSpace(selector[i])) i++;
                    start = i;
                }
            }

            // Find end of compound
            bool inBrackets = false;
            int parenDepth = 0; // tracks :pseudo(...) nesting, e.g. the '+' in nth-child(2n+1)
            char inQuote = '\0';

            while (i < selector.Length)
            {
                char c = selector[i];
                bool inGroup = inBrackets || parenDepth > 0;

                if (inQuote != '\0')
                {
                    if (c == '\\')
                    {
                        i = SkipEscape(selector, i);
                        continue;
                    }
                    if (c == inQuote) inQuote = '\0';
                }
                else if (c == '\\')
                {
                    // CSS escape: what follows is part of the identifier (".a\>b", ".md\:flex",
                    // "#\31 23" where the space ends the hex escape rather than starting a descendant).
                    i = SkipEscape(selector, i);
                    continue;
                }
                else if (c == '\'' || c == '\"')
                {
                    inQuote = c;
                }
                else if (c == '[')
                {
                    inBrackets = true;
                }
                else if (c == ']')
                {
                    inBrackets = false;
                }
                else if (c == '(')
                {
                    parenDepth++;
                }
                else if (c == ')')
                {
                    if (parenDepth > 0) parenDepth--;
                }
                else if (!inGroup)
                {
                    if (c == '>' || c == '+' || c == '~') break;
                    if (char.IsWhiteSpace(c))
                    {
                        // Peek ahead to see if it's a combinator
                        int next = i;
                        while (next < selector.Length && char.IsWhiteSpace(selector[next])) next++;
                        if (next < selector.Length && (selector[next] == '>' || selector[next] == '+' || selector[next] == '~'))
                        {
                            // Whitespace followed by combinator is ignored as a separator
                            i = next;
                            continue; // Re-evaluate at combinator
                        }
                        else
                        {
                            // Whitespace separator means next is a descendant
                            break;
                        }
                    }
                }
                i++;
            }

            var length = i - start;
            if (length <= 0 || inBrackets || parenDepth != 0 || inQuote != '\0') return null;

            var compoundSpan = selector.Slice(start, length).Trim();
            var compound = ParseCompound(compoundSpan, nestingDepth);
            if (compound is null) return null;

            // Build linked list: rightmost is the root
            current = new Selector(compound.Value, combinator, current);

            while (i < selector.Length && char.IsWhiteSpace(selector[i])) i++;
        }

        return current;
    }

    private static CompoundSelector? ParseCompound(ReadOnlySpan<char> span, int nestingDepth)
    {
        string tagName = string.Empty;
        string id = string.Empty;
        var classes = new List<string>();
        var attributes = new List<AttributeFilter>();
        var pseudoClasses = new List<PseudoClassFilter>();

        int i = 0;
        if (i < span.Length && span[i] == '*')
        {
            tagName = "*";
            i++;
        }
        else if (i < span.Length && IsIdentStart(span, i))
        {
            tagName = ReadIdentifier(span, ref i);
        }

        while (i < span.Length)
        {
            char c = span[i];
            if (c == '#')
            {
                i++;
                string nextId = ReadIdentifier(span, ref i);
                if (nextId.Length == 0) return null;
                if (id.Length == 0)
                    id = nextId;
                else if (!string.Equals(id, nextId, StringComparison.Ordinal))
                    attributes.Add(new AttributeFilter("id", nextId, AttributeOperator.Equals) { IdSelector = true });
            }
            else if (c == '.')
            {
                i++;
                string nextClass = ReadIdentifier(span, ref i);
                if (nextClass.Length == 0) return null;
                classes.Add(nextClass);
            }
            else if (c == '[')
            {
                i++;
                // Skip whitespace
                while (i < span.Length && char.IsWhiteSpace(span[i])) i++;

                int nameStart = i;
                bool nameEscaped = false;
                while (i < span.Length && !char.IsWhiteSpace(span[i]) && span[i] != '=' && span[i] != ']' && span[i] != '*' && span[i] != '^' && span[i] != '$' && span[i] != '~' && span[i] != '|' && span[i] != '!')
                {
                    // "[xlink\:href]": an escaped character (and a hex escape's closing space) is part of the name.
                    if (span[i] == '\\') { nameEscaped = true; i = SkipEscape(span, i); }
                    else i++;
                }
                if (i == nameStart) return null;
                string attrName = nameEscaped ? Unescape(span.Slice(nameStart, i - nameStart)) : span.Slice(nameStart, i - nameStart).ToString();

                while (i < span.Length && char.IsWhiteSpace(span[i])) i++;

                if (i < span.Length && span[i] == ']')
                {
                    attributes.Add(new AttributeFilter(attrName, string.Empty, AttributeOperator.Exists));
                    i++;
                }
                else if (i < span.Length)
                {
                    AttributeOperator op = AttributeOperator.Equals;
                    if (span[i] == '=') { op = AttributeOperator.Equals; i++; }
                    else if (i + 1 < span.Length)
                    {
                        char c1 = span[i];
                        char c2 = span[i + 1];
                        if (c1 == '~' && c2 == '=') { op = AttributeOperator.Includes; i += 2; }
                        else if (c1 == '^' && c2 == '=') { op = AttributeOperator.StartsWith; i += 2; }
                        else if (c1 == '$' && c2 == '=') { op = AttributeOperator.EndsWith; i += 2; }
                        else if (c1 == '*' && c2 == '=') { op = AttributeOperator.Substring; i += 2; }
                        else if (c1 == '!' && c2 == '=') { op = AttributeOperator.NotEquals; i += 2; }
                        else if (c1 == '|' && c2 == '=') { op = AttributeOperator.DashMatch; i += 2; }
                        else return null; // invalid operator
                    }
                    else return null;

                    while (i < span.Length && char.IsWhiteSpace(span[i])) i++;

                    string val;
                    if (i < span.Length && (span[i] == '\"' || span[i] == '\''))
                    {
                        val = ReadQuotedString(span, ref i);
                    }
                    else
                    {
                        int valStart = i;
                        bool valueEscaped = false;
                        while (i < span.Length && span[i] != ']' && !char.IsWhiteSpace(span[i]))
                        {
                            if (span[i] == '\\') { valueEscaped = true; i = SkipEscape(span, i); }
                            else i++;
                        }
                        if (valStart == i) return null; // an empty value must be quoted
                        val = valueEscaped ? Unescape(span.Slice(valStart, i - valStart)) : span.Slice(valStart, i - valStart).ToString();
                    }

                    // Optional case-insensitivity flag: [attr=value i] or [attr=value I]
                    while (i < span.Length && char.IsWhiteSpace(span[i])) i++;
                    bool caseInsensitive = false, flagged = false;
                    if (i < span.Length && (span[i] is 'i' or 'I' or 's' or 'S') &&
                        (i + 1 >= span.Length || char.IsWhiteSpace(span[i + 1]) || span[i + 1] == ']'))
                    {
                        caseInsensitive = span[i] is 'i' or 'I';
                        flagged = true;
                        i++;
                        while (i < span.Length && char.IsWhiteSpace(span[i])) i++;
                    }

                    if (i >= span.Length || span[i] != ']') return null;
                    attributes.Add(new AttributeFilter(attrName, val, op, caseInsensitive)
                    {
                        HtmlCaseInsensitive = !flagged && HtmlUtils.IsCaseInsensitiveAttributeValue(attrName),
                    });
                    i++; // Skip ]
                }
                else return null;
            }
            else if (c == ':')
            {
                i++;
                int start = i;
                while (i < span.Length && (char.IsLetterOrDigit(span[i]) || span[i] == '-')) i++;
                if (i == start) return null;
                string name = span.Slice(start, i - start).ToString().ToLowerInvariant();

                if (i < span.Length && span[i] == '(')
                {
                    // Functional pseudo-class
                    i++;
                    int argStart = i;
                    int depth = 1;
                    char argQuote = '\0';
                    while (i < span.Length && depth > 0)
                    {
                        char a = span[i];
                        if (argQuote != '\0')
                        {
                            if (a == '\\') { i++; }
                            else if (a == argQuote) argQuote = '\0';
                        }
                        else if (a is '"' or '\'') argQuote = a;
                        else if (a == '\\') { i++; } // escaped character, e.g. a literal ')' in :contains(\))
                        else if (a == '(') depth++;
                        else if (a == ')') depth--;
                        if (depth > 0) i++;
                    }
                    if (depth != 0 || i >= span.Length) return null;
                    string arg = span.Slice(argStart, i - argStart).ToString().Trim();
                    if (i < span.Length) i++; // Skip ')'

                    if (name is "nth-child" or "nth-of-type" or "nth-last-child" or "nth-last-of-type")
                    {
                        // :nth-child(An+B of S) counts only the siblings that match S.
                        Selector[]? ofSelectors = null;
                        bool invalidOf = false;
                        if (name is "nth-child" or "nth-last-child")
                        {
                            int of = IndexOfOfKeyword(arg);
                            if (of >= 0)
                            {
                                ofSelectors = ParseList(arg.AsSpan(of + 2), nestingDepth + 1);
                                if (ofSelectors.Length == 0) invalidOf = true;
                                arg = arg.Substring(0, of).Trim();
                            }
                        }
                        if (invalidOf || !TryParseNth(arg, out int nthA, out int nthB))
                        {
                            nthA = 0;
                            nthB = int.MinValue;
                        }
                        var type = name switch
                        {
                            "nth-of-type" => PseudoClassType.NthOfType,
                            "nth-last-child" => PseudoClassType.NthLastChild,
                            "nth-last-of-type" => PseudoClassType.NthLastOfType,
                            _ => PseudoClassType.NthChild
                        };
                        pseudoClasses.Add(new PseudoClassFilter(type, arg, null, nthA, nthB, ofSelectors));
                    }
                    else if (name is "not" or "is" or "where" or "matches" or "any")
                    {
                        // :is() and :where() take forgiving selector lists (invalid branches are dropped);
                        // :not() is unforgiving.
                        bool forgiving = name is "is" or "where" or "matches" or "any";
                        var inner = forgiving
                            ? ParseList(arg.AsSpan(), nestingDepth + 1, forgiving: true)
                            : ParseList(arg.AsSpan(), nestingDepth + 1);
                        if (inner.Length == 0)
                        {
                            pseudoClasses.Add(new PseudoClassFilter(PseudoClassType.Unsupported, name));
                        }
                        else
                        {
                            var type = name == "not" ? PseudoClassType.Not
                                         : name == "where" ? PseudoClassType.Where
                                         : PseudoClassType.Is;
                            pseudoClasses.Add(new PseudoClassFilter(type, arg, InnerSelectors: inner));
                        }
                    }
                    else if (name == "has")
                    {
                        var inner = ParseRelativeList(arg, nestingDepth + 1);
                        pseudoClasses.Add(inner.Length == 0
                            ? new PseudoClassFilter(PseudoClassType.Unsupported, name)
                            : new PseudoClassFilter(PseudoClassType.Has, arg, InnerSelectors: inner));
                    }
                    else if (name == "contains")
                    {
                        pseudoClasses.Add(new PseudoClassFilter(PseudoClassType.Contains, Unquote(arg)));
                    }
                    else if (name is "lang" or "dir" or "heading")
                    {
                        // The arguments are kept as one normalised comma-separated string, read without
                        // allocating at match time: "en,de-*" for :lang, "rtl" for :dir, "1,2" for :heading.
                        var type = name switch { "lang" => PseudoClassType.Lang, "dir" => PseudoClassType.Dir, _ => PseudoClassType.Heading };
                        if (TryNormalizePseudoArg(type, arg, out string normalized))
                            pseudoClasses.Add(new PseudoClassFilter(type, normalized));
                        else
                            pseudoClasses.Add(new PseudoClassFilter(PseudoClassType.Unsupported, name));
                    }
                    else
                    {
                        pseudoClasses.Add(new PseudoClassFilter(PseudoClassType.Unsupported, name));
                    }
                }
                else
                {
                    var type = name switch
                    {
                        "first-child" => PseudoClassType.FirstChild,
                        "last-child" => PseudoClassType.LastChild,
                        "only-child" => PseudoClassType.OnlyChild,
                        "first-of-type" => PseudoClassType.FirstOfType,
                        "last-of-type" => PseudoClassType.LastOfType,
                        "only-of-type" => PseudoClassType.OnlyOfType,
                        "empty" => PseudoClassType.Empty,
                        "root" => PseudoClassType.Root,
                        "scope" => PseudoClassType.Scope,
                        "checked" => PseudoClassType.Checked,
                        "disabled" => PseudoClassType.Disabled,
                        "enabled" => PseudoClassType.Enabled,
                        "required" => PseudoClassType.Required,
                        "optional" => PseudoClassType.Optional,
                        "link" or "any-link" => PseudoClassType.AnyLink,
                        "read-only" => PseudoClassType.ReadOnly,
                        "read-write" => PseudoClassType.ReadWrite,
                        "placeholder-shown" => PseudoClassType.PlaceholderShown,
                        "default" => PseudoClassType.Default,
                        "in-range" => PseudoClassType.InRange,
                        "out-of-range" => PseudoClassType.OutOfRange,
                        "open" => PseudoClassType.Open,
                        "heading" => PseudoClassType.Heading,
                        "defined" => PseudoClassType.Defined,
                        _ => PseudoClassType.Unsupported,
                    };
                    pseudoClasses.Add(new PseudoClassFilter(type, type == PseudoClassType.Unsupported ? name : ""));
                }
            }
            else
            {
                // Never silently discard an invalid token and match the valid prefix.
                return null;
            }
        }

        return new CompoundSelector(tagName, id, classes.ToArray(), attributes.ToArray(), pseudoClasses.ToArray());
    }

    private static string ReadQuotedString(ReadOnlySpan<char> span, ref int i)
    {
        char quote = span[i++];
        int valStart = i;
        bool hasEscape = false;
        while (i < span.Length && span[i] != quote)
        {
            if (span[i] == '\\')
            {
                hasEscape = true;
                i = SkipEscape(span, i);
                continue;
            }
            i++;
        }

        string result;
        if (!hasEscape)
        {
            result = span.Slice(valStart, i - valStart).ToString();
        }
        else
        {
            var sb = new System.Text.StringBuilder(i - valStart);
            int p = valStart;
            while (p < i)
            {
                if (span[p] == '\\' && p + 1 < i)
                {
                    p++;
                    if (char.IsAsciiHexDigit(span[p]))
                    {
                        int hexStart = p;
                        while (p < i && p - hexStart < 6 && char.IsAsciiHexDigit(span[p])) p++;
                        int code = int.Parse(span.Slice(hexStart, p - hexStart), System.Globalization.NumberStyles.HexNumber);
                        if (code == 0 || code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF)) code = 0xFFFD;
                        sb.Append(char.ConvertFromUtf32(code));
                        if (p < i && char.IsWhiteSpace(span[p])) p++;
                    }
                    else
                    {
                        sb.Append(span[p++]);
                    }
                }
                else
                {
                    sb.Append(span[p++]);
                }
            }
            result = sb.ToString();
        }

        if (i < span.Length) i++; // skip closing quote
        return result;
    }

    // :has() takes an unforgiving relative selector list ("> a", "+ p", "img"); each branch is
    // anchored at :scope so that matching can require the chain to start at the element being tested.
    private static Selector[] ParseRelativeList(string arg, int nestingDepth)
    {
        if (nestingDepth > MaxNestingDepth) return Array.Empty<Selector>();
        if (string.IsNullOrWhiteSpace(arg)) return Array.Empty<Selector>();
        var parts = new List<Selector>();
        int start = 0, depth = 0;
        char quote = '\0';
        for (int i = 0; i <= arg.Length; i++)
        {
            if (i < arg.Length)
            {
                char c = arg[i];
                if (quote != '\0')
                {
                    if (c == '\\') i++;
                    else if (c == quote) quote = '\0';
                    continue;
                }
                if (c == '\\') { i++; continue; }
                if (c is '"' or '\'') { quote = c; continue; }
                if (c is '(' or '[') { depth++; continue; }
                if (c is ')' or ']')
                {
                    if (depth == 0) return Array.Empty<Selector>();
                    depth--;
                    continue;
                }
                if (c != ',' || depth > 0) continue;
            }

            var part = arg.AsSpan(start, i - start).Trim();
            start = i + 1;
            if (part.IsEmpty) return Array.Empty<Selector>();
            // "> a" becomes ":scope > a"; a bare "a" becomes ":scope a" (a descendant).
            if (ParseChain((":scope " + part.ToString()).AsSpan(), nestingDepth) is not { } chain)
                return Array.Empty<Selector>();
            parts.Add(chain);
        }
        if (quote != '\0' || depth != 0) return Array.Empty<Selector>();
        return parts.ToArray();
    }

    private static bool TryNormalizePseudoArg(PseudoClassType type, string arg, out string normalized)
    {
        normalized = string.Empty;
        var span = arg.AsSpan().Trim();
        if (span.IsEmpty) return false;

        if (type == PseudoClassType.Dir)
        {
            if (span.Equals("ltr", StringComparison.OrdinalIgnoreCase)) { normalized = "ltr"; return true; }
            if (span.Equals("rtl", StringComparison.OrdinalIgnoreCase)) { normalized = "rtl"; return true; }
            return false;
        }

        if (type == PseudoClassType.Heading)
        {
            var levels = new List<string>();
            int start = 0;
            for (int i = 0; i <= span.Length; i++)
            {
                if (i < span.Length && span[i] != ',') continue;
                var part = span.Slice(start, i - start).Trim();
                start = i + 1;
                if (part.Length != 1 || part[0] is < '1' or > '6') return false;
                levels.Add(part.ToString());
            }
            if (levels.Count == 0) return false;
            normalized = string.Join(',', levels);
            return true;
        }

        // :lang(en, "de-*"): comma-separated identifiers or quoted strings, none empty.
        var tags = new List<string>();
        int s = 0;
        char q = '\0';
        for (int i = 0; i <= span.Length; i++)
        {
            if (i < span.Length)
            {
                char c = span[i];
                if (q != '\0')
                {
                    if (c == '\\') i++;
                    else if (c == q) q = '\0';
                    continue;
                }
                if (c is '"' or '\'') { q = c; continue; }
                if (c != ',') continue;
            }
            var raw = span.Slice(s, i - s).Trim();
            s = i + 1;
            if (raw.IsEmpty) return false;
            string unquoted = Unquote(raw.ToString()).Trim().ToLowerInvariant();
            if (unquoted.Length == 0) return false;
            tags.Add(unquoted);
        }
        if (q != '\0' || tags.Count == 0) return false;
        normalized = string.Join(',', tags);
        return true;
    }

    // Finds the "of" keyword of :nth-child(An+B of S), returning its index or -1.
    private static int IndexOfOfKeyword(string arg)
    {
        for (int i = 1; i + 2 < arg.Length; i++)
        {
            if (char.IsWhiteSpace(arg[i - 1]) && (arg[i] is 'o' or 'O') && (arg[i + 1] is 'f' or 'F'))
            {
                char next = arg[i + 2];
                if (char.IsWhiteSpace(next) || next is '.' or '#' or '[' or ':' or '*')
                    return i;
            }
        }
        return -1;
    }

    private static string Unquote(string arg)
    {
        var s = arg.AsSpan().Trim();
        if (s.Length >= 2 && (s[0] is '"' or '\'') && s[^1] == s[0]) s = s[1..^1];
        if (s.IndexOf('\\') < 0) return s.ToString();

        var sb = new System.Text.StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length) i++;
            sb.Append(s[i]);
        }
        return sb.ToString();
    }

    // Returns the index just past the escape that starts at the backslash at i.
    private static int SkipEscape(ReadOnlySpan<char> span, int i)
    {
        i++;
        if (i >= span.Length) return span.Length;
        if (!char.IsAsciiHexDigit(span[i])) return i + 1;
        int hexStart = i;
        while (i < span.Length && i - hexStart < 6 && char.IsAsciiHexDigit(span[i])) i++;
        if (i < span.Length && char.IsWhiteSpace(span[i])) i++;
        return i;
    }

    private static bool IsIdentChar(char c) => char.IsLetterOrDigit(c) || c is '-' or '_' || c >= '\u0080';

    private static bool IsIdentStart(ReadOnlySpan<char> span, int i) =>
        span[i] == '\\' || char.IsLetter(span[i]) || span[i] is '_' or '-' || span[i] >= '\u0080';

    // Reads a CSS identifier starting at i, resolving escapes: "\:" is a literal ':' (Tailwind's
    // "md\:flex"), "\31 " is U+0031 (an id that starts with a digit is written "#\31 23").
    private static string ReadIdentifier(ReadOnlySpan<char> span, ref int i)
    {
        int start = i;
        while (i < span.Length && IsIdentChar(span[i])) i++;
        if (i >= span.Length || span[i] != '\\') return span.Slice(start, i - start).ToString();

        var sb = new System.Text.StringBuilder();
        sb.Append(span.Slice(start, i - start));
        while (i < span.Length)
        {
            char c = span[i];
            if (IsIdentChar(c))
            {
                sb.Append(c);
                i++;
            }
            else if (c == '\\' && i + 1 < span.Length)
            {
                AppendEscape(span, ref i, sb);
            }
            else
            {
                break;
            }
        }
        return sb.ToString();
    }

    // Decodes a backslash escape at span[i] into sb and moves i past it (and past the one
    // whitespace that may end a hex escape). Requires i + 1 < span.Length.
    private static void AppendEscape(ReadOnlySpan<char> span, ref int i, System.Text.StringBuilder sb)
    {
        i++;
        if (char.IsAsciiHexDigit(span[i]))
        {
            int hexStart = i;
            while (i < span.Length && i - hexStart < 6 && char.IsAsciiHexDigit(span[i])) i++;
            int code = int.Parse(span.Slice(hexStart, i - hexStart), System.Globalization.NumberStyles.HexNumber);
            if (code == 0 || code > 0x10FFFF || (code >= 0xD800 && code <= 0xDFFF)) code = 0xFFFD;
            sb.Append(char.ConvertFromUtf32(code));
            if (i < span.Length && char.IsWhiteSpace(span[i])) i++; // one whitespace ends a hex escape
        }
        else
        {
            sb.Append(span[i]);
            i++;
        }
    }

    // Resolves every escape in an attribute name or unquoted value; other characters pass through.
    private static string Unescape(ReadOnlySpan<char> raw)
    {
        var sb = new System.Text.StringBuilder(raw.Length);
        int i = 0;
        while (i < raw.Length)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length) AppendEscape(raw, ref i, sb);
            else if (raw[i] == '\\') i++; // a lone trailing backslash stands for nothing
            else sb.Append(raw[i++]);
        }
        return sb.ToString();
    }

    // Parses the CSS An+B microsyntax used by :nth-child() etc.: "odd", "even", "<integer>",
    // or "<optional-sign><optional-a>n<optional-sign-and-b>" (e.g. "2n+1", "-n+3", "n").
    // On failure, returns false with a=0/b=int.MinValue - a formula that can never match a real sibling index.
    private static bool TryParseNth(string raw, out int a, out int b)
    {
        a = 0;
        b = int.MinValue;

        var s = raw.AsSpan().Trim();
        if (s.IsEmpty) return false;

        if (s.Equals("odd", StringComparison.OrdinalIgnoreCase)) { a = 2; b = 1; return true; }
        if (s.Equals("even", StringComparison.OrdinalIgnoreCase)) { a = 2; b = 0; return true; }

        int nIndex = -1;
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] is 'n' or 'N') { nIndex = i; break; }
        }

        if (nIndex < 0)
        {
            if (!int.TryParse(s, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int literal))
                return false;
            a = 0;
            b = literal;
            return true;
        }

        var aPart = s.Slice(0, nIndex).Trim();
        if (aPart.IsEmpty || (aPart.Length == 1 && aPart[0] == '+')) a = 1;
        else if (aPart.Length == 1 && aPart[0] == '-') a = -1;
        else if (!int.TryParse(aPart, System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out a))
        {
            a = 0;
            return false;
        }

        var bPart = s.Slice(nIndex + 1).Trim();
        if (bPart.IsEmpty) { b = 0; return true; }

        // Allow "+ 1" / "- 1" (optional whitespace between sign and digits) without stackalloc.
        char sign = bPart[0];
        if (sign is not ('+' or '-')) { a = 0; return false; }

        var digits = bPart.Slice(1).TrimStart();
        if (digits.IsEmpty) { a = 0; return false; }
        if (!long.TryParse(digits, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long mag))
        {
            a = 0;
            return false;
        }

        long signed = sign == '-' ? -mag : mag;
        if (signed < int.MinValue || signed > int.MaxValue)
        {
            a = 0;
            return false;
        }

        b = (int)signed;
        return true;
    }
}