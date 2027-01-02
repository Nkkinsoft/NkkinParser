using System.Text;

namespace NkkinParser.XPath;

internal enum XFn : byte
{
    // XPath 1.0 core library
    Last, Position, Count, Id, LocalName, NamespaceUri, Name,
    String, Concat, StartsWith, Contains, SubstringBefore, SubstringAfter, Substring, StringLength, NormalizeSpace, Translate,
    Boolean, Not, True, False, Lang,
    Number, Sum, Floor, Ceiling, Round,
    // Extensions for HTML
    EndsWith, LowerCase, UpperCase, HasClass,
}

internal sealed class XFunctionCall : XExpr
{
    private readonly XFn _fn;
    private readonly XExpr[] _args;

    private static readonly Dictionary<string, (XFn Fn, int Min, int Max, XPathValueKind Kind)> Table = new(StringComparer.Ordinal)
    {
        ["last"] = (XFn.Last, 0, 0, XPathValueKind.Number),
        ["position"] = (XFn.Position, 0, 0, XPathValueKind.Number),
        ["count"] = (XFn.Count, 1, 1, XPathValueKind.Number),
        ["id"] = (XFn.Id, 1, 1, XPathValueKind.NodeSet),
        ["local-name"] = (XFn.LocalName, 0, 1, XPathValueKind.String),
        ["namespace-uri"] = (XFn.NamespaceUri, 0, 1, XPathValueKind.String),
        ["name"] = (XFn.Name, 0, 1, XPathValueKind.String),
        ["string"] = (XFn.String, 0, 1, XPathValueKind.String),
        ["concat"] = (XFn.Concat, 2, int.MaxValue, XPathValueKind.String),
        ["starts-with"] = (XFn.StartsWith, 2, 2, XPathValueKind.Boolean),
        ["contains"] = (XFn.Contains, 2, 2, XPathValueKind.Boolean),
        ["substring-before"] = (XFn.SubstringBefore, 2, 2, XPathValueKind.String),
        ["substring-after"] = (XFn.SubstringAfter, 2, 2, XPathValueKind.String),
        ["substring"] = (XFn.Substring, 2, 3, XPathValueKind.String),
        ["string-length"] = (XFn.StringLength, 0, 1, XPathValueKind.Number),
        ["normalize-space"] = (XFn.NormalizeSpace, 0, 1, XPathValueKind.String),
        ["translate"] = (XFn.Translate, 3, 3, XPathValueKind.String),
        ["boolean"] = (XFn.Boolean, 1, 1, XPathValueKind.Boolean),
        ["not"] = (XFn.Not, 1, 1, XPathValueKind.Boolean),
        ["true"] = (XFn.True, 0, 0, XPathValueKind.Boolean),
        ["false"] = (XFn.False, 0, 0, XPathValueKind.Boolean),
        ["lang"] = (XFn.Lang, 1, 1, XPathValueKind.Boolean),
        ["number"] = (XFn.Number, 0, 1, XPathValueKind.Number),
        ["sum"] = (XFn.Sum, 1, 1, XPathValueKind.Number),
        ["floor"] = (XFn.Floor, 1, 1, XPathValueKind.Number),
        ["ceiling"] = (XFn.Ceiling, 1, 1, XPathValueKind.Number),
        ["round"] = (XFn.Round, 1, 1, XPathValueKind.Number),
        ["ends-with"] = (XFn.EndsWith, 2, 2, XPathValueKind.Boolean),
        ["lower-case"] = (XFn.LowerCase, 1, 1, XPathValueKind.String),
        ["upper-case"] = (XFn.UpperCase, 1, 1, XPathValueKind.String),
        ["has-class"] = (XFn.HasClass, 1, 1, XPathValueKind.Boolean),
    };

    private readonly XPathValueKind _kind;

    public XFunctionCall(string name, XExpr[] args)
    {
        if (!Table.TryGetValue(name, out var entry))
            throw new XPathException($"Unknown XPath function '{name}()'.");
        if (args.Length < entry.Min || args.Length > entry.Max)
            throw new XPathException(entry.Min == entry.Max
                ? $"{name}() takes {entry.Min} argument(s), not {args.Length}."
                : $"{name}() takes {entry.Min} to {(entry.Max == int.MaxValue ? "any number of" : entry.Max.ToString())} arguments, not {args.Length}.");
        _fn = entry.Fn;
        _args = args;
        _kind = entry.Kind;
    }

    public override XPathValueKind? StaticKind => _kind;

    public override bool DependsOnPosition =>
        _fn is XFn.Last or XFn.Position || _args.Any(a => a.DependsOnPosition);

    public override XValue Eval(in XContext context)
    {
        switch (_fn)
        {
            case XFn.Last: return XValue.Number(context.Size);
            case XFn.Position: return XValue.Number(context.Position);
            case XFn.Count: return XValue.Number(_args[0].Eval(context).AsNodeSet("count()").Count);
            case XFn.Id: return Id(context);
            case XFn.LocalName: return XValue.String(OptionalNode(context) is { } a ? XPathNodes.LocalName(a) : string.Empty);
            case XFn.NamespaceUri: return XValue.String(OptionalNode(context) is { } b ? XPathNodes.NamespaceUri(b) : string.Empty);
            case XFn.Name: return XValue.String(OptionalNode(context) is { } c ? XPathNodes.QualifiedName(c) : string.Empty);
            case XFn.String: return XValue.String(StringArg(context, 0));
            case XFn.Concat:
            {
                var sb = new StringBuilder();
                foreach (var arg in _args) sb.Append(arg.Eval(context).AsString());
                return XValue.String(sb.ToString());
            }
            case XFn.StartsWith: return XValue.Boolean(Span(context, 0).StartsWith(Span(context, 1), StringComparison.Ordinal));
            case XFn.EndsWith: return XValue.Boolean(Span(context, 0).EndsWith(Span(context, 1), StringComparison.Ordinal));
            case XFn.Contains: return XValue.Boolean(Span(context, 0).Contains(Span(context, 1), StringComparison.Ordinal));
            case XFn.SubstringBefore:
            {
                string s = Str(context, 0), t = Str(context, 1);
                int i = s.IndexOf(t, StringComparison.Ordinal);
                return XValue.String(i < 0 ? string.Empty : s[..i]);
            }
            case XFn.SubstringAfter:
            {
                string s = Str(context, 0), t = Str(context, 1);
                int i = s.IndexOf(t, StringComparison.Ordinal);
                return XValue.String(i < 0 ? string.Empty : s[(i + t.Length)..]);
            }
            case XFn.Substring: return XValue.String(Substring(context));
            case XFn.StringLength: return XValue.Number(StringLength(StringArg(context, 0)));
            case XFn.NormalizeSpace: return XValue.String(NormalizeSpace(StringArg(context, 0)));
            case XFn.Translate: return XValue.String(Translate(Str(context, 0), Str(context, 1), Str(context, 2)));
            case XFn.Boolean: return XValue.Boolean(_args[0].EvalBoolean(context));
            case XFn.Not: return XValue.Boolean(!_args[0].EvalBoolean(context));
            case XFn.True: return XValue.True;
            case XFn.False: return XValue.False;
            case XFn.Lang: return XValue.Boolean(Lang(context.Node, Str(context, 0)));
            case XFn.Number: return XValue.Number(_args.Length == 0 ? XPathConvert.StringToNumber(XPathNodes.StringValue(context.Node)) : _args[0].Eval(context).AsNumber());
            case XFn.Sum:
            {
                double sum = 0;
                foreach (var n in _args[0].Eval(context).AsNodeSet("sum()")) sum += XPathConvert.StringToNumber(XPathNodes.StringValue(n));
                return XValue.Number(sum);
            }
            case XFn.Floor: return XValue.Number(Math.Floor(_args[0].Eval(context).AsNumber()));
            case XFn.Ceiling: return XValue.Number(Math.Ceiling(_args[0].Eval(context).AsNumber()));
            case XFn.Round: return XValue.Number(Round(_args[0].Eval(context).AsNumber()));
            case XFn.LowerCase: return XValue.String(Str(context, 0).ToLowerInvariant());
            case XFn.UpperCase: return XValue.String(Str(context, 0).ToUpperInvariant());
            case XFn.HasClass:
                return XValue.Boolean(!context.Node.IsAttribute && context.Node.Node is Element e && e.HasClass(Str(context, 0)));
            default: throw new XPathException("Unsupported function.");
        }
    }

    private string Str(in XContext context, int index) => _args[index].Eval(context).AsString();

    // Attribute and literal arguments are read in place, without a node-set or a string copy.
    private ReadOnlySpan<char> Span(in XContext context, int index)
    {
        var arg = _args[index];
        if (arg is XLiteral literal) return literal.Value;
        if (XFast.AttributeName(arg) is { } name) return XFast.TryAttribute(context, name, out var value) ? value : default;
        return Str(context, index);
    }

    // string(), string-length(), normalize-space() default to the context node.
    private string StringArg(in XContext context, int index) =>
        _args.Length > index ? Str(context, index) : XPathNodes.StringValue(context.Node);

    private XNode? OptionalNode(in XContext context)
    {
        if (_args.Length == 0) return context.Node;
        var nodes = _args[0].Eval(context).AsNodeSet("This function");
        return nodes.Count > 0 ? nodes[0] : null;
    }

    // XPath round(): halves round towards positive infinity; NaN, infinities, zeros, and exact
    // integers stay untouched without IEEE 754 double-rounding from x + 0.5.
    internal static double Round(double x)
    {
        if (double.IsNaN(x) || double.IsInfinity(x) || x == 0) return x;
        if (Math.Abs(x) >= 4503599627370496.0) return x; // >= 2^52 is already an exact integer
        if (x < 0 && x >= -0.5) return -0.0;
        double f = Math.Floor(x);
        return x - f >= 0.5 ? f + 1.0 : f;
    }

    private static bool HasSurrogate(string s)
    {
        foreach (char c in s) if (char.IsSurrogate(c)) return true;
        return false;
    }

    private static int StringLength(string s)
    {
        if (!HasSurrogate(s)) return s.Length;
        int count = 0;
        foreach (var _ in s.EnumerateRunes()) count++;
        return count;
    }

    private string Substring(in XContext context)
    {
        string s = Str(context, 0);
        double start = Round(_args[1].Eval(context).AsNumber());
        double end = _args.Length > 2 ? start + Round(_args[2].Eval(context).AsNumber()) : double.PositiveInfinity;
        if (double.IsNaN(start) || double.IsNaN(end)) return string.Empty;

        if (!HasSurrogate(s))
        {
            double first = Math.Max(start, 1);
            double last = Math.Min(end, s.Length + 1);
            if (last <= first) return string.Empty;
            int from = (int)first - 1;
            return s.Substring(from, (int)last - 1 - from);
        }

        // XPath 1.0 §4.2 counts Unicode characters (scalar values), not UTF-16 code units.
        double firstRune = Math.Max(start, 1);
        if (end <= firstRune) return string.Empty;
        var sb = new StringBuilder();
        int pos = 1;
        foreach (var rune in s.EnumerateRunes())
        {
            if (pos >= firstRune && pos < end) sb.Append(rune);
            pos++;
            if (pos >= end) break;
        }
        return sb.ToString();
    }

    internal static string NormalizeSpace(string s)
    {
        var span = s.AsSpan().Trim(" \t\r\n");
        if (span.IsEmpty) return string.Empty;
        bool changed = span.Length != s.Length;
        var sb = new StringBuilder(span.Length);
        bool space = false;
        foreach (char c in span)
        {
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                if (space || c != ' ') changed = true;
                space = true;
                continue;
            }
            if (space) sb.Append(' ');
            space = false;
            sb.Append(c);
        }
        return changed ? sb.ToString() : s;
    }

    private static string Translate(string s, string from, string to)
    {
        if (from.Length == 0) return s;
        if (!HasSurrogate(s) && !HasSurrogate(from) && !HasSurrogate(to))
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                int i = from.IndexOf(c);
                if (i < 0) sb.Append(c);
                else if (i < to.Length) sb.Append(to[i]);
            }
            return sb.ToString();
        }

        var fromRunes = new List<Rune>(from.Length);
        foreach (var r in from.EnumerateRunes()) fromRunes.Add(r);
        var toRunes = new List<Rune>(to.Length);
        foreach (var r in to.EnumerateRunes()) toRunes.Add(r);

        var outSb = new StringBuilder(s.Length);
        foreach (var r in s.EnumerateRunes())
        {
            int i = fromRunes.IndexOf(r);
            if (i < 0) outSb.Append(r);
            else if (i < toRunes.Count) outSb.Append(toRunes[i]);
        }
        return outSb.ToString();
    }

    private static bool Lang(XNode context, string language)
    {
        for (Node? n = context.Node; n != null; n = n.Parent)
        {
            if (n is not Element e) continue;
            string? value = e.GetAttribute("xml:lang") ?? e.GetAttribute("lang");
            if (value is null) continue;
            return value.Equals(language, StringComparison.OrdinalIgnoreCase)
                || (value.Length > language.Length && value[language.Length] == '-' && value.StartsWith(language, StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }

    private XValue Id(in XContext context)
    {
        var value = _args[0].Eval(context);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (value.Kind == XPathValueKind.NodeSet)
            foreach (var n in value.Nodes!) AddTokens(ids, XPathNodes.StringValue(n));
        else
            AddTokens(ids, value.AsString());

        var result = new List<XNode>();
        if (ids.Count == 0) return XValue.Set(result);

        var root = XPathNodes.Root(context.Node.Node);
        var idLookup = ids.GetAlternateLookup<ReadOnlySpan<char>>();
        var found = new HashSet<string>(StringComparer.Ordinal);
        var foundLookup = found.GetAlternateLookup<ReadOnlySpan<char>>();
        var walker = new Node.ElementWalker(root);
        for (var e = walker.Next(); e is not null; e = walker.Next())
        {
            // The first element with a given id wins, as getElementById does.
            if (e.ReadAttributes.TryGetSpan("id", out var idSpan) && !idSpan.IsEmpty &&
                idLookup.Contains(idSpan) && foundLookup.Add(idSpan))
            {
                result.Add(new XNode(e));
                if (found.Count == ids.Count) break;
            }
        }
        return XValue.Set(result);
    }

    private static void AddTokens(HashSet<string> ids, string text)
    {
        foreach (var token in text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)) ids.Add(token);
    }
}
