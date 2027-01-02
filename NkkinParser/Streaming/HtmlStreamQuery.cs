using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NkkinParser.Selectors;

namespace NkkinParser;

/// <summary>Receives one match of <see cref="HtmlStreamQuery.ForEach"/>. Return <see langword="false"/> to stop reading.</summary>
public delegate bool StreamMatchHandler(StreamMatch match);

/// <summary>
/// One element matched by <see cref="HtmlStreamQuery"/>. Valid only during the callback: copy what you
/// need, or call <see cref="ToElement"/> to get a detached element you can keep.
/// </summary>
public readonly ref struct StreamMatch
{
    private readonly Element _element;
    private readonly string _contextTag;
    private readonly ElementNamespace _contextNamespace;
    private readonly bool _quirks;

    internal StreamMatch(ReadOnlySpan<char> outerHtml, Element element, int index, string contextTag, ElementNamespace contextNamespace, bool quirks, int earliestOpenMatchIndex = int.MaxValue)
    {
        _quirks = quirks;
        OuterHtml = outerHtml;
        _element = element;
        Index = index;
        _contextTag = contextTag;
        _contextNamespace = contextNamespace;
        EarliestOpenMatchIndex = earliestOpenMatchIndex;
    }

    internal int EarliestOpenMatchIndex { get; }

    /// <summary>The source markup of the element, from its start tag to its end tag (or to where it was implicitly closed).</summary>
    public ReadOnlySpan<char> OuterHtml { get; }

    /// <summary>The 0-based position of the match among all matches, in document order of start tags.</summary>
    public int Index { get; }

    /// <summary>The element's tag name (lower case for HTML, camelCase restored for SVG).</summary>
    public string TagName => _element.TagName;

    /// <summary>The element's namespace.</summary>
    public ElementNamespace Namespace => _element.Namespace;

    /// <summary>The attributes of the start tag.</summary>
    public AttributeCollection Attributes => _element.Attributes;

    /// <summary>The value of attribute <paramref name="name"/> (case-insensitive), or <see langword="null"/>.</summary>
    public string? GetAttribute(string name) => _element.GetAttribute(name);

    /// <summary>
    /// Parses <see cref="OuterHtml"/> (in the context of the element's parent) into a detached element
    /// with its whole subtree, as <see cref="HtmlParser.ParseFragment(string, string)"/> would.
    /// </summary>
    public Element ToElement() => StreamQueryEngine.BuildElement(OuterHtml.ToString(), _element, _contextTag, _contextNamespace, _quirks);
}

/// <summary>
/// CSS selector queries that run on the token stream without building the document's DOM. Only the
/// open elements (and, for sibling selectors, their earlier siblings) are kept while reading, so a
/// large page costs little memory, and <see cref="QuerySelector(ReadOnlySpan{char}, string)"/> stops
/// reading at its first match.
/// </summary>
/// <remarks>
/// The tree is followed with the common HTML rules (implied <c>html</c>/<c>head</c>/<c>body</c>,
/// <c>tbody</c> and <c>tr</c>, auto-closing <c>p</c>/<c>li</c>/<c>dd</c>/<c>dt</c>/cells/options,
/// void elements, inline SVG and MathML) but not the full tree construction algorithm, so badly
/// misnested markup (formatting tags crossing blocks, content foster-parented out of tables) can
/// match differently from <see cref="DocumentExtensions.QuerySelectorAll(Document, string, Indexing.DocumentIndex?)"/>.
/// Selectors that need to see later content cannot run on a stream and throw
/// <see cref="NotSupportedException"/>: <c>:has()</c>, <c>:empty</c>, <c>:contains()</c>,
/// <c>:placeholder-shown</c>, <c>:last-child</c>, <c>:only-child</c>, <c>:nth-last-child()</c> and the
/// <c>-of-type</c> variants that look ahead. Template content is inert, as for document queries.
/// </remarks>
public static class HtmlStreamQuery
{
    /// <summary>Every element matching <paramref name="selector"/>, in document order, each parsed into a detached element with its subtree.</summary>
    public static ImmutableArray<Element> QuerySelectorAll(ReadOnlySpan<char> html, string selector)
    {
        var results = new List<(int Index, Element Element)>();
        StreamQueryEngine.Run(html, selector, StreamQueryEngine.Mode.Capture, (match) =>
        {
            results.Add((match.Index, match.ToElement()));
            return true;
        });
        results.Sort((a, b) => a.Index.CompareTo(b.Index));
        var builder = ImmutableArray.CreateBuilder<Element>(results.Count);
        foreach (var (_, element) in results) builder.Add(element);
        return builder.MoveToImmutable();
    }

    /// <summary>The first element matching <paramref name="selector"/> in document order, or <see langword="null"/>. Reading stops once that element ends.</summary>
    public static Element? QuerySelector(ReadOnlySpan<char> html, string selector)
    {
        Element? found = null;
        StreamQueryEngine.Run(html, selector, StreamQueryEngine.Mode.First, (match) =>
        {
            if (match.Index != 0) return true;
            found = match.ToElement();
            return false;
        });
        return found;
    }

    /// <summary>How many elements match <paramref name="selector"/>. Nothing is copied or parsed beyond the tags.</summary>
    public static int Count(ReadOnlySpan<char> html, string selector) =>
        StreamQueryEngine.Run(html, selector, StreamQueryEngine.Mode.Count, null);

    /// <summary>
    /// The value of <paramref name="attributeName"/> on each element matching <paramref name="selector"/>, in
    /// document order (elements without the attribute are skipped). Read straight from the start tags:
    /// <c>SelectAttributeValues(html, "a[href]", "href")</c> lists the links of a page without parsing it.
    /// </summary>
    public static ImmutableArray<string> SelectAttributeValues(ReadOnlySpan<char> html, string selector, string attributeName)
    {
        ArgumentNullException.ThrowIfNull(attributeName);
        var values = ImmutableArray.CreateBuilder<string>();
        StreamQueryEngine.Run(html, selector, StreamQueryEngine.Mode.Attribute, null, (element) =>
        {
            if (element.ReadAttributes.TryGetValue(attributeName, out var value)) values.Add(value);
            return true;
        });
        return values.DrainToImmutable();
    }

    /// <summary>Decodes <paramref name="html"/> using <see cref="EncodingDetector"/> and runs <see cref="QuerySelectorAll(ReadOnlySpan{char}, string)"/>.</summary>
    public static ImmutableArray<Element> QuerySelectorAll(ReadOnlySpan<byte> html, string selector) =>
        QuerySelectorAll(DecodeBytes(html).AsSpan(), selector);

    /// <summary>Decodes <paramref name="html"/> using <see cref="EncodingDetector"/> and runs <see cref="QuerySelector(ReadOnlySpan{char}, string)"/>.</summary>
    public static Element? QuerySelector(ReadOnlySpan<byte> html, string selector) =>
        QuerySelector(DecodeBytes(html).AsSpan(), selector);

    /// <summary>Decodes <paramref name="html"/> using <see cref="EncodingDetector"/> and runs <see cref="Count(ReadOnlySpan{char}, string)"/>.</summary>
    public static int Count(ReadOnlySpan<byte> html, string selector) =>
        Count(DecodeBytes(html).AsSpan(), selector);

    /// <summary>Decodes <paramref name="html"/> using <see cref="EncodingDetector"/> and runs <see cref="SelectAttributeValues(ReadOnlySpan{char}, string, string)"/>.</summary>
    public static ImmutableArray<string> SelectAttributeValues(ReadOnlySpan<byte> html, string selector, string attributeName) =>
        SelectAttributeValues(DecodeBytes(html).AsSpan(), selector, attributeName);

    /// <summary>Decodes <paramref name="html"/> using <see cref="EncodingDetector"/> and runs <see cref="QueryValues(ReadOnlySpan{char}, string)"/>.</summary>
    public static ImmutableArray<string> QueryValues(ReadOnlySpan<byte> html, string selector) =>
        QueryValues(DecodeBytes(html).AsSpan(), selector);

    /// <summary>Decodes <paramref name="html"/> using <see cref="EncodingDetector"/> and runs <see cref="QueryValue(ReadOnlySpan{char}, string)"/>.</summary>
    public static string? QueryValue(ReadOnlySpan<byte> html, string selector) =>
        QueryValue(DecodeBytes(html).AsSpan(), selector);

    private static string DecodeBytes(ReadOnlySpan<byte> html)
    {
        var encoding = EncodingDetector.Detect(html);
        var preamble = encoding.Preamble;
        if (!preamble.IsEmpty && html.StartsWith(preamble)) html = html.Slice(preamble.Length);
        return encoding.GetString(html);
    }

    /// <summary>
    /// Scrapy/Parsel-style values straight from the text, without building a DOM, like
    /// <see cref="QueryValueExtensions.QueryValues"/>: <c>"a::attr(href)"</c> reads the attribute from each
    /// matching start tag, <c>"h1::text"</c> the text nodes directly inside each match, and a selector without
    /// a pseudo-element each match's whole text. Each branch of a list needs an element selector (there is no
    /// root to read a bare <c>::text</c> from).
    /// </summary>
    /// <exception cref="ArgumentException">A branch has no element selector or an unknown pseudo-element.</exception>
    public static ImmutableArray<string> QueryValues(ReadOnlySpan<char> html, string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var branches = QueryValueExtensions.Parse(selector);
        foreach (var branch in branches)
            if (branch.Selector is null) throw new ArgumentException("Each branch needs an element selector before its pseudo-element.", nameof(selector));

        var values = ImmutableArray.CreateBuilder<string>();
        if (CanShareSelector(branches) || branches.Length == 1)
        {
            ReadBranch(html, string.Join(", ", branches.Select(b => b.Selector)), branches[0], values);
        }
        else
        {
            foreach (var branch in branches) ReadBranch(html, branch.Selector!, branch, values);
        }
        return values.DrainToImmutable();
    }

    /// <summary>The first value <see cref="QueryValues(ReadOnlySpan{char}, string)"/> would return, or null (stops reading at the first match that yields a value).</summary>
    public static string? QueryValue(ReadOnlySpan<char> html, string selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var branches = QueryValueExtensions.Parse(selector);
        foreach (var branch in branches)
            if (branch.Selector is null) throw new ArgumentException("Each branch needs an element selector before its pseudo-element.", nameof(selector));

        if (CanShareSelector(branches) || branches.Length == 1)
            return ReadFirstBranch(html, string.Join(", ", branches.Select(b => b.Selector)), branches[0]);

        foreach (var branch in branches)
        {
            if (ReadFirstBranch(html, branch.Selector!, branch) is { } found) return found;
        }
        return null;
    }

    private static bool CanShareSelector(QueryValueExtensions.Branch[] branches)
    {
        if (branches.Length <= 1) return false;
        var first = branches[0];
        for (int i = 1; i < branches.Length; i++)
        {
            if (branches[i].Read != first.Read ||
                !string.Equals(branches[i].Attribute, first.Attribute, StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static string? ReadFirstBranch(ReadOnlySpan<char> html, string selector, QueryValueExtensions.Branch branch)
    {
        if (branch.Read == QueryValueExtensions.Read.TextContent)
            return QuerySelector(html, selector)?.TextContent;

        if (branch.Read == QueryValueExtensions.Read.Attribute)
        {
            string name = branch.Attribute!;
            string? found = null;
            StreamQueryEngine.Run(html, selector, StreamQueryEngine.Mode.Attribute, null, element =>
            {
                if (element.ReadAttributes.TryGetValue(name, out var value))
                {
                    found = value;
                    return false;
                }
                return true;
            });
            return found;
        }

        // OwnText: stop as soon as we see a match with a direct text child and no earlier match remains open.
        string? firstOwnText = null;
        int bestIndex = int.MaxValue;
        StreamQueryEngine.Run(html, selector, StreamQueryEngine.Mode.Capture, match =>
        {
            if (match.Index >= bestIndex) return match.EarliestOpenMatchIndex < bestIndex;
            var el = match.ToElement();
            for (var child = el.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is Text text)
                {
                    firstOwnText = text.Data;
                    bestIndex = match.Index;
                    return match.EarliestOpenMatchIndex < bestIndex;
                }
            }
            return bestIndex == int.MaxValue || match.EarliestOpenMatchIndex < bestIndex;
        });
        return firstOwnText;
    }

    private static void ReadBranch(ReadOnlySpan<char> html, string selector, QueryValueExtensions.Branch branch, ImmutableArray<string>.Builder values)
    {
        if (branch.Read == QueryValueExtensions.Read.Attribute)
        {
            // Start tags hold the attributes: no subtree is captured.
            string name = branch.Attribute!;
            StreamQueryEngine.Run(html, selector, StreamQueryEngine.Mode.Attribute, null, element =>
            {
                if (element.ReadAttributes.TryGetValue(name, out var value)) values.Add(value);
                return true;
            });
            return;
        }
        foreach (var element in QuerySelectorAll(html, selector)) QueryValueExtensions.Collect(element, branch, values);
    }

    /// <summary>
    /// Calls <paramref name="handler"/> for each element matching <paramref name="selector"/>, when the
    /// element ends (so an element is reported after the matches it contains; <see cref="StreamMatch.Index"/>
    /// gives the document order). Returns the number of matches reported.
    /// </summary>
    public static int ForEach(ReadOnlySpan<char> html, string selector, StreamMatchHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return StreamQueryEngine.Run(html, selector, StreamQueryEngine.Mode.Capture, handler);
    }
}

internal sealed class StreamQueryEngine
{
    internal enum Mode : byte { Count, Attribute, Capture, First }

    private readonly struct Open(Element element, int start, int matchIndex)
    {
        public readonly Element Element = element;
        public readonly int Start = start;
        public readonly int MatchIndex = matchIndex; // -1 when this element is not a match
    }

    private readonly struct Closed(Open open, int end, string contextTag, ElementNamespace contextNamespace)
    {
        public readonly Open Open = open;
        public readonly int End = end;
        public readonly string ContextTag = contextTag;
        public readonly ElementNamespace ContextNamespace = contextNamespace;
    }

    private static readonly SelectorCache Cache = new(128);

    private readonly CompiledSelector _selector;
    private readonly bool _keepSiblings;
    private readonly bool _capture;
    private readonly Func<Element, bool>? _onStart;
    private readonly Document _document = new();
    private readonly List<Open> _stack = new();
    private readonly List<Closed> _closed = new();
    // Closed elements that nothing refers to any more, reused for later start tags (only when the
    // selector never looks at earlier siblings, so closed elements leave the tree).
    private readonly Stack<Element> _pool = new();
    private Element? _html, _head, _body;
    private int _templates;
    // Decided by the first token that leaves the parser's "initial" mode: no DOCTYPE, or a legacy one, is full
    // quirks mode, where a <table> does not close an open <p>.
    internal bool? _quirks;
    private object? _matchState;
    private bool _matchStateInitialized;
    // Open HTML p/a/select/li/dd-dt counts, so the scope scans for them are skipped when none is
    // open (otherwise deeply nested input costs O(depth) per tag).
    private int _openP, _openA, _openSelect, _openLi, _openDdDt;
    private int _matches;
    private bool _stopped;

    private StreamQueryEngine(CompiledSelector selector, bool capture, Func<Element, bool>? onStart)
    {
        _selector = selector;
        _capture = capture;
        _onStart = onStart;
        _keepSiblings = Inspect(selector.Roots);
    }

    public static int Run(ReadOnlySpan<char> source, string selector, Mode mode, StreamMatchHandler? handler, Func<Element, bool>? onStart = null)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var engine = new StreamQueryEngine(Cache.GetOrAdd(selector), mode is Mode.Capture or Mode.First, onStart);
        var tokenizer = new HtmlTokenizer(source);
        var interner = new StringInterner(null!);
        var attributes = new AttributeCollection();
        int reported = 0;

        while (true)
        {
            var top = engine.Current;
            tokenizer.AllowCData = top is { Namespace: not ElementNamespace.Html };
            tokenizer.AllowRawText = top is null or { Namespace: ElementNamespace.Html }
                || ForeignContent.IsHtmlIntegrationPoint(top) || ForeignContent.IsMathTextIntegrationPoint(top);

            var token = tokenizer.NextToken();
            if (token.Kind == HtmlTokenKind.Eof) break;
            int start = Offset(source, token.Value);
            int end = start + token.Value.Length;

            if (engine._quirks is null)
            {
                if (token.Kind == HtmlTokenKind.Doctype) engine._quirks = HtmlParser.DoctypeIsFullQuirks(token.Value);
                else if (token.Kind is HtmlTokenKind.TagStart or HtmlTokenKind.TagEnd
                         || (token.Kind is HtmlTokenKind.Text or HtmlTokenKind.RawText && !IsWhitespace(token.Value)))
                    engine._quirks = true;
            }

            switch (token.Kind)
            {
                case HtmlTokenKind.TagStart:
                {
                    string name = interner.InternLowercase(HtmlUtils.ExtractTagName(token.Value));
                    attributes.Clear();
                    tokenizer.GetAttributes(token, attributes, interner);
                    bool allowRawText = tokenizer.AllowRawText;
                    engine.StartTag(name, attributes, HtmlUtils.IsSelfClosingStartTag(token.Value), start, end);
                    if (allowRawText && name == "plaintext") tokenizer.SwitchToPlaintext();
                    break;
                }
                case HtmlTokenKind.TagEnd:
                    engine.EndTag(interner.InternLowercase(HtmlUtils.ExtractTagName(token.Value)), start, end);
                    break;
                case HtmlTokenKind.Text:
                    if (engine._body is null && engine._templates == 0 && !IsWhitespace(token.Value))
                        engine.EnsureBody(start);
                    break;
            }

            if (engine._stopped) return engine._matches;

            if (engine._closed.Count > 0)
            {
                if (!engine.Report(source, handler, ref reported)) return reported;
            }
        }

        // Like the parser, the document always ends up with html, head and body.
        engine.EnsureBody(source.Length);
        engine.PopTo(0, source.Length, source.Length);
        engine.Report(source, handler, ref reported);
        return handler is null ? engine._matches : reported;
    }

    private int EarliestOpenMatchIndex()
    {
        int earliest = int.MaxValue;
        for (int i = 0; i < _stack.Count; i++)
        {
            int idx = _stack[i].MatchIndex;
            if (idx >= 0 && idx < earliest) earliest = idx;
        }
        return earliest;
    }

    private bool Report(ReadOnlySpan<char> source, StreamMatchHandler? handler, ref int reported)
    {
        int earliestOpen = EarliestOpenMatchIndex();
        for (int ci = 0; ci < _closed.Count; ci++)
        {
            if (handler is null) continue;
            var closed = _closed[ci];
            int earliestRemaining = earliestOpen;
            for (int r = ci + 1; r < _closed.Count; r++)
            {
                int idx = _closed[r].Open.MatchIndex;
                if (idx >= 0 && idx < earliestRemaining) earliestRemaining = idx;
            }
            reported++;
            var open = closed.Open;
            var match = new StreamMatch(source[open.Start..closed.End], open.Element, open.MatchIndex, closed.ContextTag, closed.ContextNamespace, _quirks == true, earliestRemaining);
            if (!handler(match))
            {
                ReleaseClosed();
                return false;
            }
        }
        ReleaseClosed();
        return true;
    }

    private void ReleaseClosed()
    {
        foreach (var closed in _closed)
            if (Reusable(closed.Open.Element)) Release(closed.Open.Element);
        _closed.Clear();
    }

    private static int Offset(ReadOnlySpan<char> source, ReadOnlySpan<char> part) =>
        part.IsEmpty && source.IsEmpty ? 0 :
        (int)(Unsafe.ByteOffset(ref MemoryMarshal.GetReference(source), ref MemoryMarshal.GetReference(part)) / sizeof(char));

    private static bool IsWhitespace(ReadOnlySpan<char> text)
    {
        foreach (char c in text) if (!HtmlUtils.IsHtmlSpace(c)) return false;
        return true;
    }

    private Element? Current => _stack.Count > 0 ? _stack[^1].Element : null;

    // ---- Selector inspection ---------------------------------------------------------------

    // Returns true when matching needs earlier siblings; throws for selectors that need later content.
    private static bool Inspect(Selector[] roots)
    {
        bool siblings = false;
        var pending = new Stack<Selector>(roots);
        while (pending.Count > 0)
        {
            for (var s = pending.Pop(); s != null; s = s.Next)
            {
                if (s.Next is not null && s.Combinator is Combinator.NextSibling or Combinator.SubsequentSibling) siblings = true;
                foreach (var pseudo in s.Compound.PseudoClasses ?? [])
                {
                    switch (pseudo.Type)
                    {
                        case PseudoClassType.FirstChild or PseudoClassType.NthChild or PseudoClassType.FirstOfType or PseudoClassType.NthOfType
                            or PseudoClassType.Disabled or PseudoClassType.Enabled or PseudoClassType.ReadWrite or PseudoClassType.ReadOnly
                            or PseudoClassType.InRange or PseudoClassType.OutOfRange:
                            siblings = true;
                            break;
                        case PseudoClassType.LastChild or PseudoClassType.LastOfType or PseudoClassType.NthLastChild
                            or PseudoClassType.NthLastOfType or PseudoClassType.OnlyChild or PseudoClassType.OnlyOfType
                            or PseudoClassType.Empty or PseudoClassType.Has or PseudoClassType.Contains or PseudoClassType.PlaceholderShown
                            or PseudoClassType.Dir or PseudoClassType.Default:
                            throw new NotSupportedException(
                                $"The selector uses a pseudo-class that depends on content after the element ({pseudo.Type}); streaming queries cannot evaluate it. Parse the document and use QuerySelectorAll instead.");
                    }
                    if (pseudo.InnerSelectors is { } inner) foreach (var i in inner) pending.Push(i);
                }
            }
        }
        return siblings;
    }

    // ---- Tree following --------------------------------------------------------------------

    private Element Insert(string name, ElementNamespace ns, AttributeCollection? attributes, int start, bool push, int end = -1)
    {
        var element = _pool.TryPop(out var pooled) ? pooled : new Element();
        element.TagName = ns == ElementNamespace.Html ? name : ForeignContent.AdjustTagName(ns, name);
        element.Namespace = ns;
        if (attributes is not null)
        {
            for (int i = 0; i < attributes.Count; i++)
                element.Attributes.Add(attributes.GetNameAt(i), attributes.GetValueSpanAt(i));
            if (ns != ElementNamespace.Html) ForeignContent.AdjustAttributes(element);
        }

        Node parent = Current ?? (Node)_document;
        parent.AppendChildUnchecked(element);

        if (!_matchStateInitialized)
        {
            _matchState = _selector.CreateMatchState(_quirks == true);
            _matchStateInitialized = true;
        }

        int matchIndex = -1;
        if (_templates == 0 && _selector.MatchesWithScope(element, null, _matchState))
        {
            matchIndex = _matches++;
            if (_onStart is not null && !_onStart(element)) _stopped = true;
        }

        var open = new Open(element, start, _capture ? matchIndex : -1);
        if (push)
        {
            _stack.Add(open);
            if (element.IsTemplate) _templates++;
            Count(element, 1);
        }
        else Close(open, Current, end < 0 ? start : end);
        return element;
    }

    private void EnsureHtml(int start)
    {
        if (_html is not null) return;
        _html = Insert("html", ElementNamespace.Html, null, start, push: true);
    }

    private void EnsureHead(int start, AttributeCollection? attributes = null)
    {
        EnsureHtml(start);
        if (_head is not null)
        {
            if (attributes is not null) MergeAttributes(_head, attributes);
            return;
        }
        _head = Insert("head", ElementNamespace.Html, attributes, start, push: true);
    }

    internal void EnsureBody(int start)
    {
        EnsureHtml(start);
        if (_body is not null) return;
        // Leave the head (and anything left open inside it).
        for (int i = _stack.Count - 1; i >= 0; i--)
            if (ReferenceEquals(_stack[i].Element, _head)) { PopTo(i, start, start); break; }
        _head ??= Insert("head", ElementNamespace.Html, null, start, push: false);
        _body = Insert("body", ElementNamespace.Html, null, start, push: true);
    }

    private static void MergeAttributes(Element target, AttributeCollection attributes)
    {
        for (int i = 0; i < attributes.Count; i++)
        {
            string name = attributes.GetNameAt(i);
            if (!target.ReadAttributes.Contains(name)) target.Attributes.Add(name, attributes.GetValueSpanAt(i));
        }
    }

    private void StartTag(string name, AttributeCollection attributes, bool selfClosing, int start, int end)
    {
        // Foreign content: elements under svg/math stay foreign unless a breakout tag leaves it.
        var top = Current;
        if (top is not null && top.Namespace != ElementNamespace.Html
            && !ForeignContent.IsHtmlIntegrationPoint(top)
            && !(ForeignContent.IsMathTextIntegrationPoint(top) && name is not ("mglyph" or "malignmark")))
        {
            bool breakout = ForeignContent.IsBreakout(name)
                || (name == "font" && (attributes.Contains("color") || attributes.Contains("face") || attributes.Contains("size")));
            if (!breakout)
            {
                Insert(name, top.Namespace, attributes, start, push: !selfClosing, end);
                return;
            }
            int i = _stack.Count - 1;
            while (i >= 0 && _stack[i].Element.Namespace != ElementNamespace.Html && !ForeignContent.IsHtmlIntegrationPoint(_stack[i].Element)) i--;
            PopTo(i + 1, start, start);
        }

        switch (name)
        {
            case "html":
                if (_html is null) _html = Insert("html", ElementNamespace.Html, attributes, start, push: true);
                else MergeAttributes(_html, attributes);
                return;
            case "head":
                if (_body is null && _head is null) EnsureHead(start, attributes);
                return;
            case "body":
                if (_body is not null) MergeAttributes(_body, attributes);
                else
                {
                    EnsureHtml(start);
                    for (int h = _stack.Count - 1; h >= 0; h--)
                        if (ReferenceEquals(_stack[h].Element, _head)) { PopTo(h, start, start); break; }
                    _head ??= Insert("head", ElementNamespace.Html, null, start, push: false);
                    _body = Insert("body", ElementNamespace.Html, attributes, start, push: true);
                }
                return;
            case "frameset" or "frame":
                return;
        }

        if (_templates == 0)
        {
            if (_body is null && name is "title" or "meta" or "link" or "style" or "script" or "base" or "noscript" or "template")
            {
                if (_head is null) EnsureHead(start);
            }
            else if (_body is null) EnsureBody(start);
        }
        else EnsureHtml(start);

        if (name == "svg" || name == "math")
        {
            Insert(name, name == "svg" ? ElementNamespace.Svg : ElementNamespace.MathMl, attributes, start, push: !selfClosing, end);
            return;
        }

        ApplyImpliedEnds(name, start);

        bool isVoid = HtmlUtils.IsVoidElement(name);
        Insert(name, ElementNamespace.Html, attributes, start, push: !isVoid, end);
    }

    private void ApplyImpliedEnds(string name, int start)
    {
        if (_openP > 0 && ClosesParagraph(name) && !(name == "table" && _quirks == true)) CloseInButtonScope("p", start);

        switch (name)
        {
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                if (Current is { Namespace: ElementNamespace.Html, TagName: "h1" or "h2" or "h3" or "h4" or "h5" or "h6" })
                    PopTo(_stack.Count - 1, start, start);
                break;
            case "li":
                if (_openLi > 0) CloseListItem(start, "li", null);
                break;
            case "dd" or "dt":
                if (_openDdDt > 0) CloseListItem(start, "dd", "dt");
                break;
            case "option":
                if (Current is { TagName: "option" }) PopTo(_stack.Count - 1, start, start);
                break;
            case "optgroup":
                if (Current is { TagName: "option" }) PopTo(_stack.Count - 1, start, start);
                if (Current is { TagName: "optgroup" }) PopTo(_stack.Count - 1, start, start);
                break;
            case "a" when _openA > 0:
            {
                int a = FindInScope("a", tableBoundary: true);
                if (a >= 0) PopTo(a, start, start);
                break;
            }
            case "select" or "input" or "textarea" or "keygen" when _openSelect > 0:
            {
                int select = FindInScope("select", tableBoundary: true);
                if (select >= 0) PopTo(select, start, start);
                break;
            }
            case "caption" or "colgroup" or "tbody" or "thead" or "tfoot":
                PopToTableContext(start, "table");
                break;
            case "col":
                PopToTableContext(start, "table", "colgroup");
                if (Current is { TagName: "table" }) Insert("colgroup", ElementNamespace.Html, null, start, push: true);
                break;
            case "tr":
                PopToTableContext(start, "table", "tbody", "thead", "tfoot");
                if (Current is { TagName: "table" }) Insert("tbody", ElementNamespace.Html, null, start, push: true);
                break;
            case "td" or "th":
                PopToTableContext(start, "table", "tbody", "thead", "tfoot", "tr");
                if (Current is { TagName: "table" }) Insert("tbody", ElementNamespace.Html, null, start, push: true);
                if (Current is { TagName: "tbody" or "thead" or "tfoot" }) Insert("tr", ElementNamespace.Html, null, start, push: true);
                break;
            case "table":
                // A table directly inside table structure (not in a cell) ends the open table.
                if (Current is { Namespace: ElementNamespace.Html, TagName: "table" or "tbody" or "thead" or "tfoot" or "tr" or "colgroup" })
                {
                    int t = FindInScope("table", tableBoundary: false);
                    if (t >= 0) PopTo(t, start, start);
                }
                break;
        }
    }

    // Pops cells, rows and sections until the current node is one of the given table elements
    // (only when such an element is open in the nearest table).
    private void PopToTableContext(int start, params string[] stops)
    {
        for (int i = _stack.Count - 1; i >= 0; i--)
        {
            var e = _stack[i].Element;
            if (e.Namespace != ElementNamespace.Html) return;
            if (stops.Contains(e.TagName))
            {
                if (i < _stack.Count - 1) PopTo(i + 1, start, start);
                return;
            }
            if (e.TagName is "table" or "template" or "html") return;
            if (e.TagName is not ("td" or "th" or "tr" or "tbody" or "thead" or "tfoot" or "caption" or "colgroup")) return;
        }
    }

    private static bool ClosesParagraph(string name) => name is
        "address" or "article" or "aside" or "blockquote" or "center" or "details" or "dialog" or "dir" or "div" or "dl"
        or "fieldset" or "figcaption" or "figure" or "footer" or "header" or "hgroup" or "main" or "menu" or "nav" or "ol"
        or "p" or "search" or "section" or "summary" or "ul" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "pre"
        or "listing" or "form" or "plaintext" or "table" or "hr" or "xmp" or "li" or "dd" or "dt";

    private void CloseInButtonScope(string name, int start)
    {
        for (int i = _stack.Count - 1; i >= 0; i--)
        {
            var e = _stack[i].Element;
            if (e.Namespace == ElementNamespace.Html && e.TagName == name)
            {
                PopTo(i, start, start);
                return;
            }
            if (IsScopeBoundary(e) || (e.Namespace == ElementNamespace.Html && e.TagName == "button")) return;
        }
    }

    private void CloseListItem(int start, string a, string? b)
    {
        for (int i = _stack.Count - 1; i >= 0; i--)
        {
            var e = _stack[i].Element;
            if (e.Namespace == ElementNamespace.Html && (e.TagName == a || e.TagName == b))
            {
                PopTo(i, start, start);
                return;
            }
            if (e.Namespace == ElementNamespace.Html && IsSpecial(e.TagName) && e.TagName is not ("address" or "div" or "p")) return;
            if (e.Namespace != ElementNamespace.Html && IsScopeBoundary(e)) return;
        }
    }

    private int FindInScope(string name, bool tableBoundary)
    {
        for (int i = _stack.Count - 1; i >= 0; i--)
        {
            var e = _stack[i].Element;
            if (e.Namespace == ElementNamespace.Html && e.TagName == name) return i;
            if (e.Namespace == ElementNamespace.Html && e.TagName is "html" or "template") return -1;
            if (tableBoundary && IsScopeBoundary(e)) return -1;
        }
        return -1;
    }

    private void EndTag(string name, int start, int end)
    {
        if (Current is { Namespace: not ElementNamespace.Html } && name is "p" or "br")
        {
            int i = _stack.Count - 1;
            while (i >= 0 && _stack[i].Element.Namespace != ElementNamespace.Html) i--;
            PopTo(i + 1, start, start);
        }

        if (name == "p" && _openP == 0)
        {
            // A stray </p> stands for <p></p> once the body exists, as in the parser.
            if (_body is not null) Insert("p", ElementNamespace.Html, null, start, push: false, end);
            return;
        }

        switch (name)
        {
            case "html" or "body" or "br":
                return;
            case "head":
                if (_head is not null)
                    for (int h = _stack.Count - 1; h >= 0; h--)
                        if (ReferenceEquals(_stack[h].Element, _head)) { PopTo(h, start, end); return; }
                return;
        }

        bool special = IsSpecial(name);
        bool table = name is "table" or "tbody" or "thead" or "tfoot" or "tr" or "td" or "th" or "caption" or "colgroup" or "template";
        for (int i = _stack.Count - 1; i >= 0; i--)
        {
            var e = _stack[i].Element;
            if (e.TagName.Equals(name, StringComparison.OrdinalIgnoreCase)
                && (e.Namespace == ElementNamespace.Html || !IsSpecial(name) || name is "title" or "style" or "script"))
            {
                PopTo(i, start, end);
                return;
            }
            if (e.Namespace == ElementNamespace.Html && e.TagName is "html") return;
            if (table)
            {
                if (name != "template" && e.Namespace == ElementNamespace.Html && e.TagName == "template") return;
                if (name is "td" or "th" or "tr" or "tbody" or "thead" or "tfoot" && e.TagName == "table") return;
                continue;
            }
            if (special)
            {
                if (IsScopeBoundary(e)) return;
                continue;
            }
            // Phrasing end tags do not cross special (block) elements.
            if (e.Namespace == ElementNamespace.Html && IsSpecial(e.TagName)) return;
        }
    }

    // Pops the stack down to (and including) index. Elements above index end at implicitEnd; the
    // element at index ends at end.
    internal void PopTo(int index, int implicitEnd, int end)
    {
        for (int i = _stack.Count - 1; i >= index; i--)
        {
            var open = _stack[i];
            _stack.RemoveAt(i);
            if (open.Element.IsTemplate) _templates--;
            Count(open.Element, -1);
            Close(open, i > 0 ? _stack[i - 1].Element : null, i == index ? end : implicitEnd);
        }
    }

    private void Count(Element element, int delta)
    {
        if (element.Namespace != ElementNamespace.Html) return;
        switch (element.TagName)
        {
            case "p": _openP += delta; break;
            case "a": _openA += delta; break;
            case "select": _openSelect += delta; break;
            case "li": _openLi += delta; break;
            case "dd" or "dt": _openDdDt += delta; break;
        }
    }

    private void Close(Open open, Element? parent, int end)
    {
        var element = open.Element;
        if (open.MatchIndex >= 0)
        {
            var context = parent ?? element;
            _closed.Add(new Closed(open, end, parent is null ? "html" : context.TagName, parent?.Namespace ?? ElementNamespace.Html));
        }

        // Nothing after this point can be a descendant of the element, so its children go. It
        // stays as an earlier sibling only when the selector looks at siblings.
        if (element.FirstChild is not null) element.RemoveAllChildren();
        if (Reusable(element))
        {
            element.Detach();
            if (open.MatchIndex < 0) Release(element);
        }
    }

    private bool Reusable(Element element) =>
        !_keepSiblings && !ReferenceEquals(element, _html) && !ReferenceEquals(element, _head) && !ReferenceEquals(element, _body);

    private void Release(Element element)
    {
        element.ResetForPool();
        if (_pool.Count < 256) _pool.Push(element);
    }

    internal static Element BuildElement(string outerHtml, Element matched, string contextTag, ElementNamespace contextNamespace, bool quirks)
    {
        if (matched.Namespace == ElementNamespace.Html && matched.TagName is "html" or "head" or "body")
        {
            // The slice has no DOCTYPE, so give it the source document's mode back.
            var document = HtmlParser.Parse(quirks ? outerHtml : "<!DOCTYPE html>" + outerHtml);
            var root = matched.TagName switch
            {
                "html" => document.DocumentElement,
                "head" => document.Head,
                _ => document.Body,
            };
            if (root is not null)
            {
                root.Remove();
                return root;
            }
        }

        foreach (var node in HtmlParser.ParseFragment(outerHtml, contextTag, contextNamespace, quirks))
            if (node is Element element) return element;

        // Nothing parsed (an implied element with no content): return a copy of the start tag.
        var copy = new Element { TagName = matched.TagName, Namespace = matched.Namespace };
        var matchedAttrs = matched.ReadAttributes;
        for (int i = 0; i < matchedAttrs.Count; i++)
            copy.Attributes.Add(matchedAttrs.GetNameAt(i), matchedAttrs.GetValueSpanAt(i));
        return copy;
    }

    private static bool IsScopeBoundary(Element e) =>
        e.Namespace == ElementNamespace.Html
            ? e.TagName is "applet" or "caption" or "html" or "table" or "td" or "th" or "marquee" or "object" or "template"
            : ForeignContent.IsHtmlIntegrationPoint(e) || ForeignContent.IsMathTextIntegrationPoint(e) || e.TagName == "annotation-xml";

    private static bool IsSpecial(string tag) => tag is
        "address" or "applet" or "area" or "article" or "aside" or "base" or "basefont" or "bgsound" or "blockquote" or "body"
        or "br" or "button" or "caption" or "center" or "col" or "colgroup" or "dd" or "details" or "dir" or "div" or "dl"
        or "dt" or "embed" or "fieldset" or "figcaption" or "figure" or "footer" or "form" or "frame" or "frameset" or "h1"
        or "h2" or "h3" or "h4" or "h5" or "h6" or "head" or "header" or "hgroup" or "hr" or "html" or "iframe" or "img"
        or "input" or "keygen" or "li" or "link" or "listing" or "main" or "marquee" or "menu" or "meta" or "nav"
        or "noembed" or "noframes" or "noscript" or "object" or "ol" or "p" or "param" or "plaintext" or "pre" or "script"
        or "search" or "section" or "select" or "source" or "style" or "summary" or "table" or "tbody" or "td" or "template"
        or "textarea" or "tfoot" or "th" or "thead" or "title" or "tr" or "track" or "ul" or "wbr" or "xmp";
}
