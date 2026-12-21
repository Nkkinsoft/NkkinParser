using System.Globalization;

namespace NkkinParser.XPath;

internal enum XTok : byte
{
    End, Number, Literal, Name, Star, PrefixStar, Variable, FunctionName, NodeType, AxisName,
    Slash, DoubleSlash, Pipe, Plus, Minus, Eq, Neq, Lt, Lte, Gt, Gte, Mul, And, Or, Mod, Div,
    LParen, RParen, LBracket, RBracket, Dot, DotDot, At, Comma, ColonColon,
}

internal readonly record struct XToken(XTok Kind, string Text, string Prefix, int Position, double Number = 0);

/// <summary>Lexer and recursive-descent parser for XPath 1.0 (W3C REC-xpath-19991116).</summary>
internal sealed class XPathParser
{
    private const int MaxRecursionDepth = 64;

    private readonly string _source;
    private readonly List<XToken> _tokens;
    private int _index;
    private int _depth;

    private XPathParser(string source)
    {
        _source = source;
        _tokens = Tokenize(source);
    }

    public static XExpr Parse(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        var parser = new XPathParser(expression);
        if (parser.Peek.Kind == XTok.End) throw new XPathException("The XPath expression is empty.");
        var expr = parser.ParseOr();
        if (parser.Peek.Kind != XTok.End) throw parser.Error($"Unexpected '{parser.Peek.Text}'");
        return expr;
    }

    private XToken Peek => _tokens[_index];
    private XToken PeekAt(int offset) => _tokens[Math.Min(_index + offset, _tokens.Count - 1)];
    private XToken Next() => _tokens[_index++];

    private void EnterRecursion()
    {
        if (++_depth > MaxRecursionDepth)
            throw Error($"Expression exceeds maximum nesting depth of {MaxRecursionDepth}");
    }

    private void ExitRecursion() => _depth--;

    private XPathException Error(string message) =>
        new($"{message} at position {Peek.Position} in XPath expression \"{_source}\".");

    private void Expect(XTok kind, string text)
    {
        if (Peek.Kind != kind) throw Error($"Expected '{text}'");
        _index++;
    }

    // ---- Expressions -------------------------------------------------------------------------

    private XExpr ParseOr()
    {
        EnterRecursion();
        try
        {
            var left = ParseAnd();
            while (Peek.Kind == XTok.Or) { _index++; left = new XBinary(XOp.Or, left, ParseAnd()); }
            return left;
        }
        finally
        {
            ExitRecursion();
        }
    }

    private XExpr ParseAnd()
    {
        var left = ParseEquality();
        while (Peek.Kind == XTok.And) { _index++; left = new XBinary(XOp.And, left, ParseEquality()); }
        return left;
    }

    private XExpr ParseEquality()
    {
        var left = ParseRelational();
        while (Peek.Kind is XTok.Eq or XTok.Neq)
        {
            var op = Next().Kind == XTok.Eq ? XOp.Eq : XOp.Neq;
            left = new XBinary(op, left, ParseRelational());
        }
        return left;
    }

    private XExpr ParseRelational()
    {
        var left = ParseAdditive();
        while (Peek.Kind is XTok.Lt or XTok.Lte or XTok.Gt or XTok.Gte)
        {
            var op = Next().Kind switch { XTok.Lt => XOp.Lt, XTok.Lte => XOp.Lte, XTok.Gt => XOp.Gt, _ => XOp.Gte };
            left = new XBinary(op, left, ParseAdditive());
        }
        return left;
    }

    private XExpr ParseAdditive()
    {
        var left = ParseMultiplicative();
        while (Peek.Kind is XTok.Plus or XTok.Minus)
        {
            var op = Next().Kind == XTok.Plus ? XOp.Add : XOp.Sub;
            left = new XBinary(op, left, ParseMultiplicative());
        }
        return left;
    }

    private XExpr ParseMultiplicative()
    {
        var left = ParseUnary();
        while (Peek.Kind is XTok.Mul or XTok.Div or XTok.Mod)
        {
            var op = Next().Kind switch { XTok.Mul => XOp.Mul, XTok.Div => XOp.Div, _ => XOp.Mod };
            left = new XBinary(op, left, ParseUnary());
        }
        return left;
    }

    private XExpr ParseUnary()
    {
        int negations = 0;
        while (Peek.Kind == XTok.Minus)
        {
            _index++;
            negations++;
        }
        var operand = ParseUnion();
        if (negations == 0) return operand;
        if (operand is XNumber n) return (negations & 1) == 1 ? new XNumber(-n.Value) : operand;
        // Double negation coerces to number (like number(x)) in XPath 1.0, so keep at most 2 layers.
        int layers = (negations & 1) == 1 ? 1 : 2;
        for (int i = 0; i < layers; i++) operand = new XNegate(operand);
        return operand;
    }

    private XExpr ParseUnion()
    {
        var first = ParsePathExpr();
        if (Peek.Kind != XTok.Pipe) return first;
        var parts = new List<XExpr> { first };
        while (Peek.Kind == XTok.Pipe)
        {
            _index++;
            parts.Add(ParsePathExpr());
        }
        return new XUnion([.. parts]);
    }

    private XExpr ParsePathExpr()
    {
        if (Peek.Kind is XTok.Variable or XTok.LParen or XTok.Literal or XTok.Number or XTok.FunctionName)
        {
            var primary = ParsePrimary();
            var predicates = ParsePredicates();
            XExpr filter = predicates.Length > 0 ? new XFilter(primary, predicates) : primary;
            if (Peek.Kind is not (XTok.Slash or XTok.DoubleSlash)) return filter;

            var steps = new List<XStep>();
            if (Next().Kind == XTok.DoubleSlash) steps.Add(DescendantOrSelfStep());
            ParseRelativePath(steps);
            return new XPath(filter, absolute: false, Optimize(steps));
        }
        return ParseLocationPath();
    }

    private XExpr ParsePrimary()
    {
        var token = Next();
        switch (token.Kind)
        {
            case XTok.Variable: return new XVariable(token.Text);
            case XTok.Literal: return new XLiteral(token.Text);
            case XTok.Number: return new XNumber(token.Number);
            case XTok.LParen:
            {
                var inner = ParseOr();
                Expect(XTok.RParen, ")");
                return inner;
            }
            case XTok.FunctionName:
            {
                Expect(XTok.LParen, "(");
                var args = new List<XExpr>();
                if (Peek.Kind != XTok.RParen)
                {
                    args.Add(ParseOr());
                    while (Peek.Kind == XTok.Comma) { _index++; args.Add(ParseOr()); }
                }
                Expect(XTok.RParen, ")");
                string name = token.Prefix.Length > 0 ? token.Prefix + ":" + token.Text : token.Text;
                return new XFunctionCall(name, [.. args]);
            }
            default:
                _index--;
                throw Error($"Unexpected '{token.Text}'");
        }
    }

    private XExpr[] ParsePredicates()
    {
        if (Peek.Kind != XTok.LBracket) return [];
        var predicates = new List<XExpr>();
        while (Peek.Kind == XTok.LBracket)
        {
            _index++;
            predicates.Add(ParseOr());
            Expect(XTok.RBracket, "]");
        }
        return [.. predicates];
    }

    // ---- Location paths ----------------------------------------------------------------------

    private XExpr ParseLocationPath()
    {
        var steps = new List<XStep>();
        bool absolute = false;
        if (Peek.Kind == XTok.Slash)
        {
            _index++;
            absolute = true;
            if (!StartsStep(Peek.Kind)) return new XPath(null, true, []);
        }
        else if (Peek.Kind == XTok.DoubleSlash)
        {
            _index++;
            absolute = true;
            steps.Add(DescendantOrSelfStep());
        }
        ParseRelativePath(steps);
        return new XPath(null, absolute, Optimize(steps));
    }

    private static bool StartsStep(XTok kind) =>
        kind is XTok.Name or XTok.Star or XTok.PrefixStar or XTok.NodeType or XTok.AxisName or XTok.At or XTok.Dot or XTok.DotDot;

    private void ParseRelativePath(List<XStep> steps)
    {
        steps.Add(ParseStep());
        while (Peek.Kind is XTok.Slash or XTok.DoubleSlash)
        {
            if (Next().Kind == XTok.DoubleSlash) steps.Add(DescendantOrSelfStep());
            steps.Add(ParseStep());
        }
    }

    private static XStep DescendantOrSelfStep() => new(XAxis.DescendantOrSelf, XNodeTest.AnyNode, []);

    private XStep ParseStep()
    {
        if (Peek.Kind == XTok.Dot) { _index++; return new XStep(XAxis.Self, XNodeTest.AnyNode, []); }
        if (Peek.Kind == XTok.DotDot) { _index++; return new XStep(XAxis.Parent, XNodeTest.AnyNode, []); }

        var axis = XAxis.Child;
        if (Peek.Kind == XTok.At)
        {
            _index++;
            axis = XAxis.Attribute;
        }
        else if (Peek.Kind == XTok.AxisName)
        {
            axis = Next().Text switch
            {
                "child" => XAxis.Child,
                "descendant" => XAxis.Descendant,
                "descendant-or-self" => XAxis.DescendantOrSelf,
                "parent" => XAxis.Parent,
                "ancestor" => XAxis.Ancestor,
                "ancestor-or-self" => XAxis.AncestorOrSelf,
                "following-sibling" => XAxis.FollowingSibling,
                "preceding-sibling" => XAxis.PrecedingSibling,
                "following" => XAxis.Following,
                "preceding" => XAxis.Preceding,
                "attribute" => XAxis.Attribute,
                "self" => XAxis.Self,
                "namespace" => XAxis.Namespace,
                var other => throw new XPathException($"Unknown axis '{other}' in XPath expression \"{_source}\"."),
            };
            Expect(XTok.ColonColon, "::");
        }

        var test = ParseNodeTest();
        return new XStep(axis, test, ParsePredicates());
    }

    private XNodeTest ParseNodeTest()
    {
        var token = Next();
        switch (token.Kind)
        {
            case XTok.Star: return new XNodeTest(XTestKind.AnyName);
            case XTok.PrefixStar: return new XNodeTest(XTestKind.PrefixAny, prefix: token.Prefix);
            case XTok.Name: return new XNodeTest(XTestKind.Name, token.Text, token.Prefix);
            case XTok.NodeType:
            {
                Expect(XTok.LParen, "(");
                string piTarget = "";
                if (token.Text == "processing-instruction" && Peek.Kind == XTok.Literal)
                    piTarget = Next().Text;
                Expect(XTok.RParen, ")");
                return token.Text switch
                {
                    "node" => XNodeTest.AnyNode,
                    "text" => new XNodeTest(XTestKind.Text),
                    "comment" => new XNodeTest(XTestKind.Comment),
                    _ => new XNodeTest(XTestKind.ProcessingInstruction, localName: piTarget),
                };
            }
            default:
                _index--;
                throw Error(token.Kind == XTok.End ? "Expected a node test" : $"Unexpected '{token.Text}'");
        }
    }

    // descendant-or-self::node()/child::x  ->  descendant::x when x's predicates do not depend on
    // the position among its siblings (//li[1] keeps its meaning); self::node() steps disappear.
    private static XStep[] Optimize(List<XStep> steps)
    {
        var result = new List<XStep>(steps.Count);
        for (int i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step.Axis == XAxis.Self && step.Test.Kind == XTestKind.Node && step.Predicates.Length == 0 && steps.Count > 1)
                continue;
            if (step.Axis == XAxis.DescendantOrSelf && step.Test.Kind == XTestKind.Node && step.Predicates.Length == 0 && i + 1 < steps.Count)
            {
                var next = steps[i + 1];
                if (next.Axis == XAxis.Child && !next.HasPositionalPredicate)
                {
                    result.Add(new XStep(XAxis.Descendant, next.Test, next.Predicates));
                    i++;
                    continue;
                }
                if (next.Axis is XAxis.Descendant or XAxis.DescendantOrSelf && next.Predicates.Length == 0)
                    continue; // //descendant::x is descendant::x
            }
            result.Add(step);
        }
        return [.. result];
    }

    // ---- Lexer -------------------------------------------------------------------------------

    private static List<XToken> Tokenize(string s)
    {
        var tokens = new List<XToken>();
        int i = 0;
        while (true)
        {
            while (i < s.Length && s[i] is ' ' or '\t' or '\r' or '\n') i++;
            if (i >= s.Length)
            {
                tokens.Add(new XToken(XTok.End, "end of expression", "", i));
                return tokens;
            }

            int start = i;
            char c = s[i];
            bool operatorContext = OperatorContext(tokens);

            switch (c)
            {
                case '(': tokens.Add(new(XTok.LParen, "(", "", start)); i++; continue;
                case ')': tokens.Add(new(XTok.RParen, ")", "", start)); i++; continue;
                case '[': tokens.Add(new(XTok.LBracket, "[", "", start)); i++; continue;
                case ']': tokens.Add(new(XTok.RBracket, "]", "", start)); i++; continue;
                case '@': tokens.Add(new(XTok.At, "@", "", start)); i++; continue;
                case ',': tokens.Add(new(XTok.Comma, ",", "", start)); i++; continue;
                case '|': tokens.Add(new(XTok.Pipe, "|", "", start)); i++; continue;
                case '+': tokens.Add(new(XTok.Plus, "+", "", start)); i++; continue;
                case '-': tokens.Add(new(XTok.Minus, "-", "", start)); i++; continue;
                case '=': tokens.Add(new(XTok.Eq, "=", "", start)); i++; continue;
                case '/':
                    if (i + 1 < s.Length && s[i + 1] == '/') { tokens.Add(new(XTok.DoubleSlash, "//", "", start)); i += 2; }
                    else { tokens.Add(new(XTok.Slash, "/", "", start)); i++; }
                    continue;
                case '!':
                    if (i + 1 < s.Length && s[i + 1] == '=') { tokens.Add(new(XTok.Neq, "!=", "", start)); i += 2; continue; }
                    throw new XPathException($"Unexpected '!' at position {i} in XPath expression \"{s}\".");
                case '<':
                    if (i + 1 < s.Length && s[i + 1] == '=') { tokens.Add(new(XTok.Lte, "<=", "", start)); i += 2; }
                    else { tokens.Add(new(XTok.Lt, "<", "", start)); i++; }
                    continue;
                case '>':
                    if (i + 1 < s.Length && s[i + 1] == '=') { tokens.Add(new(XTok.Gte, ">=", "", start)); i += 2; }
                    else { tokens.Add(new(XTok.Gt, ">", "", start)); i++; }
                    continue;
                case ':':
                    if (i + 1 < s.Length && s[i + 1] == ':') { tokens.Add(new(XTok.ColonColon, "::", "", start)); i += 2; continue; }
                    throw new XPathException($"Unexpected ':' at position {i} in XPath expression \"{s}\".");
                case '*':
                    tokens.Add(new(operatorContext ? XTok.Mul : XTok.Star, "*", "", start));
                    i++;
                    continue;
                case '"' or '\'':
                {
                    int end = s.IndexOf(c, i + 1);
                    if (end < 0) throw new XPathException($"Unterminated string literal at position {i} in XPath expression \"{s}\".");
                    tokens.Add(new(XTok.Literal, s[(i + 1)..end], "", start));
                    i = end + 1;
                    continue;
                }
                case '$':
                {
                    i++;
                    int nameStart = i;
                    if (i >= s.Length || !IsNameStart(s[i])) throw new XPathException($"Expected a variable name at position {i} in XPath expression \"{s}\".");
                    while (i < s.Length && IsNameChar(s[i])) i++;
                    if (i + 1 < s.Length && s[i] == ':' && s[i + 1] != ':' && IsNameStart(s[i + 1]))
                    {
                        i++;
                        while (i < s.Length && IsNameChar(s[i])) i++;
                    }
                    tokens.Add(new(XTok.Variable, s[nameStart..i], "", start));
                    continue;
                }
                case '.':
                    if (i + 1 < s.Length && s[i + 1] == '.') { tokens.Add(new(XTok.DotDot, "..", "", start)); i += 2; continue; }
                    if (i + 1 < s.Length && char.IsAsciiDigit(s[i + 1])) break; // a number such as .5
                    tokens.Add(new(XTok.Dot, ".", "", start));
                    i++;
                    continue;
            }

            if (char.IsAsciiDigit(c) || c == '.')
            {
                while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
                if (i < s.Length && s[i] == '.')
                {
                    i++;
                    while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
                }
                string text = s[start..i];
                tokens.Add(new(XTok.Number, text, "", start, double.Parse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture)));
                continue;
            }

            if (!IsNameStart(c)) throw new XPathException($"Unexpected '{c}' at position {i} in XPath expression \"{s}\".");

            while (i < s.Length && IsNameChar(s[i])) i++;
            string name = s[start..i];

            if (operatorContext)
            {
                var op = name switch
                {
                    "and" => XTok.And,
                    "or" => XTok.Or,
                    "mod" => XTok.Mod,
                    "div" => XTok.Div,
                    _ => throw new XPathException($"Expected an operator but found '{name}' at position {start} in XPath expression \"{s}\"."),
                };
                tokens.Add(new(op, name, "", start));
                continue;
            }

            // prefix:local or prefix:*
            if (i + 1 < s.Length && s[i] == ':' && s[i + 1] != ':')
            {
                if (s[i + 1] == '*')
                {
                    tokens.Add(new(XTok.PrefixStar, name + ":*", name, start));
                    i += 2;
                    continue;
                }
                if (IsNameStart(s[i + 1]))
                {
                    i++;
                    int localStart = i;
                    while (i < s.Length && IsNameChar(s[i])) i++;
                    string local = s[localStart..i];
                    tokens.Add(new(NextIsParen(s, i) ? XTok.FunctionName : XTok.Name, local, name, start));
                    continue;
                }
            }

            int j = i;
            while (j < s.Length && s[j] is ' ' or '\t' or '\r' or '\n') j++;
            if (j + 1 < s.Length && s[j] == ':' && s[j + 1] == ':')
                tokens.Add(new(XTok.AxisName, name, "", start));
            else if (j < s.Length && s[j] == '(')
                tokens.Add(new(name is "node" or "text" or "comment" or "processing-instruction" ? XTok.NodeType : XTok.FunctionName, name, "", start));
            else
                tokens.Add(new(XTok.Name, name, "", start));
        }
    }

    private static bool NextIsParen(string s, int i)
    {
        while (i < s.Length && s[i] is ' ' or '\t' or '\r' or '\n') i++;
        return i < s.Length && s[i] == '(';
    }

    // XPath 1.0 section 3.7: after a token that is not @, ::, (, [, ',' or an operator, '*' is the
    // multiplication operator and a name must be an operator name.
    private static bool OperatorContext(List<XToken> tokens)
    {
        if (tokens.Count == 0) return false;
        return tokens[^1].Kind is not (XTok.At or XTok.ColonColon or XTok.LParen or XTok.LBracket or XTok.Comma
            or XTok.Slash or XTok.DoubleSlash or XTok.Pipe or XTok.Plus or XTok.Minus or XTok.Eq or XTok.Neq
            or XTok.Lt or XTok.Lte or XTok.Gt or XTok.Gte or XTok.Mul or XTok.And or XTok.Or or XTok.Mod or XTok.Div);
    }

    private static bool IsNameStart(char c) => char.IsAsciiLetter(c) || c == '_' || c > 0x7F;
    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' || c > 0x7F;
}
