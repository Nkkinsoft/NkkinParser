using System.Text;

namespace NkkinParser;

/// <summary>Builds a DOM <see cref="Document"/> from HTML using a tolerant, simplified WHATWG tree-construction algorithm.</summary>
public sealed class HtmlParser : IDisposable
{
    private readonly string _input;
    /// <summary>The decoded source text being parsed.</summary>
    public string Input => _input;
    private readonly ArenaAllocator _arena;
    private readonly StringInterner _interner;
    private readonly Document _document;
    private readonly List<Element> _openElements = new();
    private readonly List<Element> _activeFormattingElements = new();
    // Number of <p> elements on the open-element stack; lets "close a p" skip its O(depth) scan
    // in the overwhelmingly common case that none is open (deeply nested markup stays linear).
    private int _openParagraphs;
    // Number of <pre>/<listing> elements open: their text keeps its whitespace exactly.
    private int _openPre;
    private int _openTables;
    private int _openTemplates;
    // The insertion mode each open <template> settled into with its first start tag ("in template":
    // a bare <tr> makes its content a table body, a <col> a column group, and so on).
    private readonly List<(Element Template, TemplateMode Mode)> _templateModes = new();
    private enum TemplateMode : byte { Unset, Body, Table, TableBody, Row, ColumnGroup }
    private Element? _current;
    private bool _parsed;
    private bool _hasEdgeSpace;
    // Text nodes created with an edge space (pooled array, returned when the parse ends).
    private Text[] _edgeTexts = [];
    private int _edgeTextCount;
    // Scope marker in the active-formatting list (td/th/caption/object/...): formatting elements
    // opened outside a cell must not be reopened inside it, or vice versa.
    private static readonly Element Marker = new() { TagName = "#marker" };
    private bool _bodyStarted;
    // The WHATWG "form element pointer": the open <form> outside templates. A nested <form> start tag
    // is ignored while it is set, so inputs keep belonging to the outer form as in browsers.
    private Element? _formElement;
    // Fragment parsing: the stack index of the context element. The context and the scaffolding below it
    // are not on the stack in the spec's algorithm, so nothing may pop them (-1 for documents).
    private int _fragmentFloor = -1;
    private Element? _headElement;
    /// <summary>The encoding chosen when constructed from bytes; <see langword="null"/> for string input.</summary>
    public Encoding? DetectedEncoding { get; private set; }

    /// <param name="input">The HTML source to parse.</param>
    /// <param name="enableNodePooling">
    /// Opt-in: when true, the DOM nodes built by this parse are returned to a shared,
    /// process-wide pool on <see cref="Dispose"/> and reused by later parses instead of
    /// being freshly allocated, which substantially cuts net allocations across repeated
    /// parse/dispose cycles (e.g. server-side scraping loops). Requires that the parsed
    /// <see cref="Document"/> tree not be read or held after this parser is disposed -
    /// disposal can hand its node objects to a later, unrelated parse. Defaults to false,
    /// which preserves the original behavior where the tree remains safely readable for as
    /// long as anything still references it, independent of the parser's lifetime.
    /// </param>
    public HtmlParser(string input, bool enableNodePooling = false)
    {
        _input = input ?? string.Empty;
        _arena = new ArenaAllocator(enablePooling: enableNodePooling);
        _interner = new StringInterner(_arena);
        _document = _arena.AllocateManaged<Document>();
        _current = null;
    }

    /// <summary>The allocator backing this parse.</summary>
    public ArenaAllocator Arena => _arena;

    /// <param name="data">The raw HTML bytes to parse; encoding is auto-detected.</param>
    /// <param name="enableNodePooling">See the <see cref="HtmlParser(string, bool)"/> overload for details.</param>
    public HtmlParser(ReadOnlySpan<byte> data, bool enableNodePooling = false)
        : this(data, transportEncoding: null, enableNodePooling)
    {
    }

    /// <param name="data">The raw HTML bytes to parse.</param>
    /// <param name="transportEncoding">
    /// The encoding declared by the transport, typically the <c>charset</c> of an HTTP
    /// <c>Content-Type</c> header (see <see cref="EncodingDetector.GetEncoding(string?)"/>). As in a
    /// browser it overrides <c>&lt;meta charset&gt;</c> but not a byte-order mark. Pass
    /// <see langword="null"/> to sniff.
    /// </param>
    /// <param name="enableNodePooling">See the <see cref="HtmlParser(string, bool)"/> overload for details.</param>
    public HtmlParser(ReadOnlySpan<byte> data, Encoding? transportEncoding, bool enableNodePooling = false)
    {
        DetectedEncoding = EncodingDetector.Detect(data, transportEncoding);
        var input = DetectedEncoding.GetString(data);
        if (input.Length > 0 && input[0] == '\uFEFF') input = input.Substring(1);
        _input = input;
        _arena = new ArenaAllocator(enablePooling: enableNodePooling);
        _interner = new StringInterner(_arena);
        _document = _arena.AllocateManaged<Document>();
        _current = null;
    }

    /// <summary>Parses raw bytes, auto-detecting the encoding.</summary>
    public static Document Parse(ReadOnlySpan<byte> data)
    {
        using var parser = new HtmlParser(data);
        return parser.Parse();
    }

    /// <summary>Parses raw bytes with a transport-declared encoding (used unless the bytes start with a byte-order mark).</summary>
    public static Document Parse(ReadOnlySpan<byte> data, Encoding? transportEncoding)
    {
        using var parser = new HtmlParser(data, transportEncoding);
        return parser.Parse();
    }

    /// <summary>Parses an HTML string in one call. The returned tree stays valid after this method returns.</summary>
    public static Document Parse(string html)
    {
        using var parser = new HtmlParser(html);
        return parser.Parse();
    }

    /// <summary>Reads <paramref name="stream"/> to the end and parses it, auto-detecting the encoding.</summary>
    public static Document Parse(System.IO.Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var ms = new System.IO.MemoryStream(stream.CanSeek ? (int)Math.Min(Math.Max(stream.Length - stream.Position, 0), int.MaxValue) : 0);
        stream.CopyTo(ms);
        return ms.TryGetBuffer(out var segment) ? Parse(segment.AsSpan()) : Parse(ms.ToArray());
    }

    /// <summary>Builds the tree. Calling it again returns the same document without re-parsing.</summary>
    public Document Parse()
    {
        if (_parsed) return _document;
        _parsed = true;

        RunTreeConstruction();
        if (!_bodyStarted)
        {
            if (_document.DocumentElement == null)
            {
                _current = AllocateElement("html");
                _document.AppendChildUnchecked(_current);
                PushOpen(_current);
            }
            EnsureBody();
        }
        if (_hasEdgeSpace) TrimBlockEdgeWhitespace();
        ReturnEdgeTexts();
        _edgeTextCount = 0;
        return _document;
    }

    /// <summary>
    /// Parses <paramref name="html"/> as the content of an element named <paramref name="contextTagName"/>
    /// (the WHATWG fragment parsing algorithm, as used by <c>innerHTML</c>). The context decides how the
    /// markup is read: <c>"tr"</c> makes bare <c>&lt;td&gt;</c> cells valid, <c>"textarea"</c> or
    /// <c>"script"</c> keeps everything as text, <c>"svg"</c> parses SVG elements. The returned nodes have
    /// no parent; insert them anywhere with <see cref="Node.AppendChild"/>.
    /// </summary>
    /// <param name="html">The markup to parse.</param>
    /// <param name="contextTagName">The tag name of the element the markup is meant for (default <c>body</c>).</param>
    public static IReadOnlyList<Node> ParseFragment(string html, string contextTagName = "body")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contextTagName);
        string lower = contextTagName.ToLowerInvariant();
        var ns = lower == "svg" ? ElementNamespace.Svg : lower == "math" ? ElementNamespace.MathMl : ElementNamespace.Html;
        return ParseFragment(html, contextTagName, ns);
    }

    internal static List<Node> ParseFragment(string html, string contextTagName, ElementNamespace contextNamespace)
    {
        using var parser = new HtmlParser(html ?? string.Empty);
        return parser.ParseFragmentCore(contextTagName, contextNamespace);
    }

    private List<Node> ParseFragmentCore(string contextTagName, ElementNamespace ns)
    {
        _parsed = true;
        var result = new List<Node>();
        string context = ns == ElementNamespace.Html ? _interner.InternLowercase(contextTagName.AsSpan()) : contextTagName;

        // Raw-text contexts: the markup is all text, decoded only where the element decodes it.
        if (ns == ElementNamespace.Html && context is "script" or "style" or "xmp" or "iframe" or "noembed" or "noframes" or "plaintext" or "textarea" or "title")
        {
            string text = context is "textarea" or "title" ? HtmlEntityDecoder.Decode(_input.AsSpan()) : _input;
            if (text.Length > 0) result.Add(new Text { Data = text });
            return result;
        }

        var root = AllocateElement("html");
        _document.AppendChildUnchecked(root);
        PushOpen(root);
        _current = root;
        bool htmlContext = context == "html" && ns == ElementNamespace.Html;
        var scaffold = new List<Element>(4) { root };

        if (!htmlContext)
        {
            _headElement = AllocateElement("head"); // detached: head-only tags stay where they are written
            _bodyStarted = true;

            // Table contexts get the table structure above them, so a bare <td> in a "tr" context or a
            // <tr> in a "tbody" context is inserted (and foster-parenting has a table to work against).
            if (ns == ElementNamespace.Html)
            {
                string[] chain = context switch
                {
                    "tbody" or "thead" or "tfoot" or "caption" or "colgroup" => ["table"],
                    "tr" => ["table", "tbody"],
                    "td" or "th" => ["table", "tbody", "tr"],
                    _ => [],
                };
                foreach (var tag in chain) scaffold.Add(OpenScaffold(tag, ElementNamespace.Html));
            }

            var contextElement = OpenScaffold(ns == ElementNamespace.Html ? context : ForeignContent.AdjustTagName(ns, context.ToLowerInvariant()), ns);
            scaffold.Add(contextElement);
            if (ns == ElementNamespace.Html && context == "form") _formElement = contextElement;
            _fragmentFloor = _openElements.Count - 1;
        }

        RunTreeConstruction();
        if (htmlContext && !_bodyStarted) EnsureBody();
        if (_hasEdgeSpace) TrimBlockEdgeWhitespace();
        ReturnEdgeTexts();
        _edgeTextCount = 0;

        // The scaffolding (root, implied table structure, context element) is not part of the fragment:
        // the fragment is everything inside it, in document order, including nodes that were
        // foster-parented or written after a stray end tag closed part of the scaffolding.
        var pending = new Stack<Node>();
        for (var node = root.LastChild; node != null; node = node.PreviousSibling) pending.Push(node);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is Element e && scaffold.Contains(e))
                for (var child = node.LastChild; child != null; child = child.PreviousSibling) pending.Push(child);
            else result.Add(node);
        }
        foreach (var node in result) node.Detach();
        return result;
    }

    private Element OpenScaffold(string tag, ElementNamespace ns)
    {
        var element = AllocateElement(tag);
        element.Namespace = ns;
        _current!.AppendChildUnchecked(element);
        PushOpen(element);
        if (ns == ElementNamespace.Html && IsMarkerElement(tag)) _activeFormattingElements.Add(Marker);
        _current = element;
        return element;
    }

    // The tokenizer-driven tree-construction loop shared by document and fragment parsing.
    private void RunTreeConstruction()
    {
        var tokenizer = new HtmlTokenizer(_input.AsSpan());

        while (true)
        {
            tokenizer.AllowCData = _current is { Namespace: not ElementNamespace.Html };
            tokenizer.AllowRawText = _current is null or { Namespace: ElementNamespace.Html } ||
                _current is { } current &&
                (ForeignContent.IsHtmlIntegrationPoint(current) || ForeignContent.IsMathTextIntegrationPoint(current));
            var token = tokenizer.NextToken();
            if (token.Kind == HtmlTokenKind.Eof) break;

            switch (token.Kind)
            {
                case HtmlTokenKind.Text:
                    HandleText(token.Value);
                    break;

                case HtmlTokenKind.TagStart:
                    HandleStartTag(ref tokenizer, token);
                    break;

                case HtmlTokenKind.TagEnd:
                    HandleEndTag(token.Value);
                    break;

                case HtmlTokenKind.Comment:
                    var comment = _arena.AllocateManaged<Comment>();
                    comment.Data = ExtractCommentData(token.Value);
                    if (_current != null) _current.AppendChildUnchecked(comment);
                    else _document.AppendChildUnchecked(comment);
                    break;

                case HtmlTokenKind.Doctype:
                    // A doctype is only meaningful before the root element; anywhere else it is ignored.
                    if (_current != null || _document.DocumentElement != null) break;
                    var doctype = _arena.AllocateManaged<Doctype>();
                    doctype.Name = ExtractDoctypeName(token.Value);
                    _document.AppendChildUnchecked(doctype);
                    break;

                case HtmlTokenKind.RawText:
                    HandleRawText(token.Value);
                    break;
            }
        }
    }

    /// <summary>
    /// Reads <paramref name="stream"/>, parses it, and exposes the resulting tree as a lazy pre-order
    /// sequence. Reading is asynchronous; tree construction itself is synchronous.
    /// </summary>
    public static async IAsyncEnumerable<Node> ParseAsync(System.IO.Stream stream, [System.Runtime.CompilerServices.EnumeratorCancellation] System.Threading.CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var buffer = new System.IO.MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);

        using var parser = buffer.TryGetBuffer(out var segment)
            ? new HtmlParser(segment.AsSpan())
            : new HtmlParser(buffer.ToArray());
        var document = parser.Parse();

        var stack = new Stack<Node>();
        if (document.DocumentElement is { } root) stack.Push(root);

        int yielded = 0;
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var node = stack.Pop();
            yield return node;

            // Hand the thread back now and then so a huge document does not monopolise it.
            if ((++yielded & 1023) == 0) await System.Threading.Tasks.Task.Yield();

            for (var child = node.LastChild; child != null; child = child.PreviousSibling)
                stack.Push(child);
        }
    }

    // The comment token spans the whole construct ("<!--x-->", "<!x>", "<?x?>"); the node keeps
    // only the data between the delimiters, so serialization does not double them.
    private static string ExtractCommentData(ReadOnlySpan<char> raw)
    {
        if (raw.StartsWith("<!--", StringComparison.Ordinal))
        {
            var body = raw.Slice(4);
            if (body.SequenceEqual(">") || body.SequenceEqual("->")) return string.Empty; // "<!-->" and "<!--->"
            if (body.EndsWith("--!>", StringComparison.Ordinal)) body = body.Slice(0, body.Length - 4);
            else if (body.EndsWith("-->", StringComparison.Ordinal)) body = body.Slice(0, body.Length - 3);
            return body.ToString();
        }

        var inner = raw.StartsWith("</", StringComparison.Ordinal) ? raw.Slice(2) : raw.Slice(1); // bogus comment: "<!x>" / "<?x?>" -> "!x" is not kept per spec, only what follows
        if (inner.EndsWith(">", StringComparison.Ordinal)) inner = inner.Slice(0, inner.Length - 1);
        if (inner.Length > 0 && inner[0] == '!') inner = inner.Slice(1);
        return inner.ToString();
    }

    // "<!DOCTYPE html PUBLIC ...>" -> "html" (ASCII lower-cased, as the spec requires).
    private string ExtractDoctypeName(ReadOnlySpan<char> raw)
    {
        int i = "<!DOCTYPE".Length;
        while (i < raw.Length && HtmlUtils.IsHtmlSpace(raw[i])) i++;
        int start = i;
        while (i < raw.Length && !HtmlUtils.IsHtmlSpace(raw[i]) && raw[i] != '>') i++;
        return _interner.InternLowercase(raw.Slice(start, i - start));
    }

    // Entities are decoded into a scratch buffer and the text is collapsed straight into its final
    // string, so a kept text node costs one string and a dropped whitespace run costs none (this
    // used to make up to three: decoded, normalized, and normalized with its edge spaces).
    [System.Runtime.CompilerServices.SkipLocalsInit]
    private void HandleText(ReadOnlySpan<char> text)
    {
        if (text.IndexOf('&') < 0)
        {
            HandleDecodedText(text);
            return;
        }

        char[]? rented = null;
        Span<char> buffer = text.Length <= 512 ? stackalloc char[512] : (rented = System.Buffers.ArrayPool<char>.Shared.Rent(text.Length));
        try
        {
            HandleDecodedText(buffer.Slice(0, HtmlEntityDecoder.DecodeIntoSpan(text, buffer)));
        }
        finally
        {
            if (rented != null) System.Buffers.ArrayPool<char>.Shared.Return(rented);
        }
    }

    private void HandleDecodedText(ReadOnlySpan<char> decoded)
    {
        if (decoded.Length == 0) return;
        if (_openTemplates > 0 && CurrentTemplateMode() == TemplateMode.ColumnGroup) return;
        if (_current is { TagName: "colgroup", Namespace: ElementNamespace.Html })
        {
            // Text ends a column group (and is then foster-parented); in a "colgroup" fragment it is dropped.
            if (TextNormalizer.IsWhiteSpaceOnly(decoded) || _openElements.Count - 1 <= _fragmentFloor) return;
            PopOpenElementsTo(_openElements.Count - 1);
        }
        if (_openPre > 0) { HandlePreText(decoded.ToString()); return; }

        // A collapsed run of whitespace next to inline content is significant ("Hello <b>x</b>"),
        // so keep one space at each edge; TrimBlockEdgeWhitespace drops the ones that turn out to
        // sit at a block boundary.
        bool lead = char.IsWhiteSpace(decoded[0]);
        bool trail = char.IsWhiteSpace(decoded[decoded.Length - 1]);
        bool whitespaceOnly = (lead || trail) && TextNormalizer.IsWhiteSpaceOnly(decoded);

        if (whitespaceOnly && !(_current?.LastChild is Element prev && IsInlineElement(prev.TagName))) return;

        if (_current == null)
        {
            _current = AllocateElement("html");
            _document.AppendChildUnchecked(_current);
            PushOpen(_current);
        }

        if (!_bodyStarted && !whitespaceOnly && _openTemplates == 0) EnsureBody();

        ReconstructActiveFormattingElements();

        if (IsInsideTableButNotCell())
        {
            if (whitespaceOnly) return;
            var textNode = _arena.AllocateManaged<Text>();
            textNode.Data = TextNormalizer.Normalize(decoded);
            FosterParent(textNode);
            return;
        }

        if (lead || trail) _hasEdgeSpace = true;

        var textNodeEl = _arena.AllocateManaged<Text>();
        textNodeEl.Data = whitespaceOnly ? " " : TextNormalizer.NormalizeWithEdgeSpaces(decoded, lead, trail);
        _current.AppendChildUnchecked(textNodeEl);
        if (lead || trail) TrackEdgeText(textNodeEl);
    }

    // Text inside <pre>/<listing>: no collapsing or trimming, and a newline right after the start tag is dropped.
    private void HandlePreText(string decoded)
    {
        if (_current is { TagName: "pre" or "listing", FirstChild: null })
        {
            if (decoded[0] == '\n') decoded = decoded.Substring(1);
            else if (decoded.Length > 1 && decoded[0] == '\r' && decoded[1] == '\n') decoded = decoded.Substring(2);
            if (decoded.Length == 0) return;
        }
        ReconstructActiveFormattingElements();
        var textNode = _arena.AllocateManaged<Text>();
        textNode.Data = decoded;
        _current!.AppendChildUnchecked(textNode);
        if (HasEdgeSpace(decoded)) TrackEdgeText(textNode);
    }

    // Removes the edge spaces HandleText kept where they end up at a block boundary
    // (start/end of a parent, or next to a non-inline element). Only the parents of text nodes that
    // were created with an edge space can hold one, so only their children are visited, each parent
    // once and in sibling order (a removed text changes only its siblings' neighbours). Text under a
    // whitespace-preserving element, or no longer in the document, is left alone.
    private void TrimBlockEdgeWhitespace()
    {
        for (int i = 0; i < _edgeTextCount; i++)
        {
            var candidate = _edgeTexts[i];
            if (candidate.TrimVisited || candidate.Parent is not Element parent) continue;
            bool trim = IsTrimmableParent(parent);
            Node? node = parent.FirstChild;
            while (node != null)
            {
                Node? next = node.NextSibling;
                if (node is Text t)
                {
                    t.TrimVisited = true;
                    if (trim) TrimEdges(t);
                }
                node = next;
            }
        }
    }

    private bool IsTrimmableParent(Element parent)
    {
        Node node = parent;
        while (true)
        {
            if (node is Element e && IsWhitespacePreserving(e.TagName)) return false;
            if (node.Parent == null) return node == _document;
            node = node.Parent;
        }
    }

    private static void TrimEdges(Text t)
    {
        var data = t.Data;
        bool startEdge = data.Length > 0 && data[0] == ' ' && !IsInlineNeighbour(t.PreviousSibling);
        bool endEdge = data.Length > 0 && data[data.Length - 1] == ' ' && !IsInlineNeighbour(t.NextSibling);
        if (!startEdge && !endEdge) return;
        int s = startEdge ? 1 : 0;
        int e = Math.Max(s, data.Length - (endEdge ? 1 : 0));
        if (e == s) t.Detach();
        else t.Data = data.Substring(s, e - s);
    }

    // Remembers a text node whose data starts or ends with a space, for TrimBlockEdgeWhitespace.
    private void TrackEdgeText(Text text)
    {
        if (_edgeTextCount == _edgeTexts.Length)
        {
            var bigger = System.Buffers.ArrayPool<Text>.Shared.Rent(Math.Max(64, _edgeTexts.Length * 2));
            Array.Copy(_edgeTexts, bigger, _edgeTextCount);
            ReturnEdgeTexts();
            _edgeTexts = bigger;
        }
        _edgeTexts[_edgeTextCount++] = text;
    }

    private void ReturnEdgeTexts()
    {
        if (_edgeTexts.Length == 0) return;
        Array.Clear(_edgeTexts, 0, _edgeTextCount);
        System.Buffers.ArrayPool<Text>.Shared.Return(_edgeTexts);
        _edgeTexts = [];
    }

    private static bool HasEdgeSpace(string data) => data.Length > 0 && (data[0] == ' ' || data[data.Length - 1] == ' ');

    private static Node? NextAfter(Node node)
    {
        for (var p = node.Parent; p != null; p = p.Parent)
            if (p.NextSibling != null) return p.NextSibling;
        return null;
    }

    private static bool IsInlineNeighbour(Node? n) =>
        n is Text || (n is Element e && IsInlineElement(e.TagName));

    private static bool IsWhitespacePreserving(string tag) =>
        tag is "script" or "style" or "textarea" or "pre" or "xmp" or "plaintext";

    private static bool IsInlineElement(string tag) =>
        tag is "a" or "abbr" or "b" or "bdi" or "bdo" or "big" or "button" or "cite" or "code" or "data" or "del"
            or "dfn" or "em" or "font" or "i" or "img" or "input" or "ins" or "kbd" or "label" or "mark" or "q"
            or "s" or "samp" or "select" or "small" or "span" or "strike" or "strong" or "sub" or "sup" or "time"
            or "tt" or "u" or "var";

    // The content of a raw-text element (<script>/<style>/<title>/<textarea>). The tokenizer
    // emits this as a separate token immediately after that element's TagStart token, so
    // `_current` here is always the raw-text element itself - HandleStartTag just set it.
    private void HandleRawText(ReadOnlySpan<char> text)
    {
        if (_current == null) return;

        string content;
        switch (_current.TagName)
        {
            case "script":
            case "style":
            case "iframe":
            case "noembed":
            case "noframes":
            case "xmp":
                // Never alter script/style source: no entity decoding, no whitespace collapsing.
                content = text.ToString();
                break;
            case "textarea":
                // Escapable raw text: entities decode, but whitespace/newlines are literal
                // default form content and must be preserved exactly.
                if (text.Length > 0 && text[0] == '\n') text = text.Slice(1);
                else if (text.Length > 1 && text[0] == '\r' && text[1] == '\n') text = text.Slice(2);
                content = HtmlEntityDecoder.Decode(text);
                break;
            default: // title
                content = TextNormalizer.Normalize(HtmlEntityDecoder.Decode(text).AsSpan());
                break;
        }

        if (content.Length == 0) return;

        var textNode = _arena.AllocateManaged<Text>();
        textNode.Data = content;
        _current.AppendChildUnchecked(textNode);
        if (HasEdgeSpace(content)) TrackEdgeText(textNode);
    }

    private void HandleStartTag(ref HtmlTokenizer tokenizer, HtmlToken token)
    {
        var tagNameSpan = HtmlUtils.ExtractTagName(token.Value);
        var tagName = _interner.InternLowercase(tagNameSpan);

        // Ensure html element exists
        if (_current == null && tagName != "html")
        {
            _current = AllocateElement("html");
            _document.AppendChildUnchecked(_current);
            PushOpen(_current);
        }

        // Handle html tag
        if (tagName == "html")
        {
            if (_document.DocumentElement != null)
            {
                // A repeated <html> only contributes attributes the first one lacks (and is ignored inside a template).
                if (_openTemplates == 0) MergeAttributes(_document.DocumentElement, ref tokenizer, token);
                return;
            }
        }

        // A second <head> is ignored (attributes and all). A second <body> only contributes attributes
        // the first one lacks; inside a template both are ignored.
        if (tagName == "head" && (_headElement != null || _bodyStarted || _openTemplates > 0)) return;
        if (tagName == "body" && _openTemplates > 0) return;
        if (tagName == "body")
        {
            foreach (var open in _openElements)
            {
                if (open.TagName == tagName)
                {
                    MergeAttributes(open, ref tokenizer, token); // first occurrence wins
                    return;
                }
            }
            if (_bodyStarted) return; // no body open (a fragment): ignored, as in the spec
        }

        // Implied <head>/<body>: content that arrives before a body opens one (and a head, if none).
        if (!_bodyStarted && _openTemplates == 0)
        {
            if (tagName == "body")
            {
                PopToHtml();
                if (_headElement == null)
                {
                    _headElement = AllocateElement("head");
                    _current?.AppendChildUnchecked(_headElement);
                }
            }
            else if (tagName is not ("html" or "head" or "frameset"))
            {
                if (IsHeadOnlyElement(tagName)) EnsureHead();
                else EnsureBody();
            }
        }

        if (HandleForeignStartTag(tokenizer, token, tagName)) return;

        // In HTML content <image> is a parse error that browsers treat as <img>.
        if (tagName == "image") tagName = "img";

        // <frame> only means something inside a frameset; in a body it is ignored.
        if (tagName == "frame") return;

        if (tagName == "form" && _formElement != null && _openTemplates == 0) return;

        // A <select> inside a <select> closes the open one and is itself dropped; <input>, <keygen> and
        // <textarea> close it and are then inserted after it, as in browsers.
        if (tagName is "select" or "input" or "keygen" or "textarea" && HasOpenSelect())
        {
            int select = _openElements.FindLastIndex(e => e.TagName == "select" && e.Namespace == ElementNamespace.Html);
            if (select <= _fragmentFloor || tagName == "select")
            {
                if (select > _fragmentFloor) PopOpenElementsTo(select);
                return;
            }
            PopOpenElementsTo(select);
        }

        // "In column group": anything but <col>/<template> ends the column group first (or is ignored
        // when the column group is a fragment's context).
        if (_current is { TagName: "colgroup", Namespace: ElementNamespace.Html } && tagName is not ("col" or "template"))
        {
            if (_openElements.Count - 1 <= _fragmentFloor) return;
            PopOpenElementsTo(_openElements.Count - 1);
        }

        // A <nobr> while one is already open closes it first (via the adoption agency).
        if (tagName == "nobr" && _openElements.Exists(e => e.TagName == "nobr"))
            RunAdoptionAgencyAlgorithm("nobr");

        // The first start tag directly inside a <template> fixes how the rest of its content parses.
        if (_openTemplates > 0)
        {
            var mode = SettleTemplateMode(tagName);
            // A column-group template takes nothing but <col> (and head-like content).
            if (mode == TemplateMode.ColumnGroup && tagName != "col" && !IsHeadOnlyElement(tagName)) return;
        }

        if (tagName is "caption" or "colgroup" or "col" or "thead" or "tbody" or "tfoot" or "tr" or "td" or "th")
        {
            // Table-structure start tags outside any table are a parse error that browsers ignore;
            // inside a <template> the template's mode decides (its content may be a bare row or cell).
            int context = TableContextIndex();
            if (context < 0) return;
            if (_openElements[context].TagName == "template")
            {
                if (!PrepareTemplateTableStart(context, tagName)) return;
            }
            else if (!PrepareTableStart(tagName)) return;
        }

        // A <table> start tag in the "in table" insertion mode acts as </table> first. That mode
        // survives foster-parented content: after <table><p>, the <p> is the current node but it was
        // moved out in front of the table, so the next <table> must still close the outer one
        // instead of nesting inside it (which made serialize -> reparse drift on every round).
        if (tagName == "table" && _openTables > 0 && IsInTableInsertionMode())
        {
            for (int i = _openElements.Count - 1; i >= 0; i--)
            {
                if (_openElements[i].TagName != "table") continue;
                if (i <= _fragmentFloor) return; // a table fragment's context: no table to close, ignore
                PopOpenElementsTo(i);
                break;
            }
        }

        // Handle anchor nesting fix
        if (tagName == "a")
        {
            for (int j = _activeFormattingElements.Count - 1; j >= 0; j--)
            {
                if (_activeFormattingElements[j] == Marker) break;
                if (_activeFormattingElements[j].TagName == "a")
                {
                    var previous = _activeFormattingElements[j];
                    RunAdoptionAgencyAlgorithm("a");
                    // Spec: then drop that <a> from both lists if the algorithm left it there (it does
                    // when the old <a> is out of scope, e.g. on the far side of a <table>).
                    int stale = _activeFormattingElements.IndexOf(previous);
                    if (stale >= 0) _activeFormattingElements.RemoveAt(stale);
                    int open = _openElements.IndexOf(previous);
                    if (open >= 0)
                    {
                        RemoveOpenAt(open);
                        _current = _openElements.Count > 0 ? _openElements[^1] : null;
                    }
                    break;
                }
            }
        }

        // Per spec, block-level, list and table start tags do not reconstruct formatting elements;
        // the elements are reopened later, inside the block, when content actually needs them.
        if (!(IsBlockElement(tagName) || IsTableTag(tagName) || tagName is "li" or "dd" or "dt"))
            ReconstructActiveFormattingElements();

        // Implied end tags, scoped so an unrelated ancestor (an outer <p>, or the <li> that owns a
        // nested <ul>) is never closed by a descendant's start tag.
        if (tagName == "p")
        {
            CloseParagraphInButtonScope();
        }
        else if (tagName == "li")
        {
            CloseListItem(dtdd: false);
            CloseParagraphInButtonScope();
        }
        else if (tagName is "dt" or "dd")
        {
            CloseListItem(dtdd: true);
            CloseParagraphInButtonScope();
        }
        else if (tagName is "rb" or "rtc" or "rp" or "rt")
        {
            // Ruby annotations end their predecessors; rp/rt leave an enclosing rtc open.
            bool keepRtc = tagName is "rp" or "rt";
            while (_current != null && (_current.TagName is "p" or "rb" or "rp" or "rt" or "option" or "optgroup" or "dd" or "dt" or "li"
                                        || (_current.TagName == "rtc" && !keepRtc)))
                PopOpenElementsTo(_openElements.Count - 1);
        }
        else if (tagName is "option" or "optgroup" or "hr")
        {
            // <option>/<optgroup>/<hr> end an open <option> (and <optgroup>) instead of nesting in it.
            if (_current?.TagName == "option") PopOpenElementsTo(_openElements.Count - 1);
            if (tagName != "option" && _current?.TagName == "optgroup") PopOpenElementsTo(_openElements.Count - 1);
            if (tagName == "hr") CloseParagraphInButtonScope();
        }
        else if (tagName is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
        {
            CloseParagraphInButtonScope();
            // Only a heading that is the *current* node is closed by another heading.
            if (_current?.TagName is "h1" or "h2" or "h3" or "h4" or "h5" or "h6")
                PopOpenElementsTo(_openElements.Count - 1);
        }
        else if (IsBlockElement(tagName))
        {
            CloseParagraphInButtonScope();
        }

        var element = AllocateElement(tagName);
        ReadAttributes(tokenizer, token, element);
        if (tagName == "head") _headElement ??= element;
        else if (tagName == "body") _bodyStarted = true;
        else if (tagName == "form" && _openTemplates == 0) _formElement = element;

        if (IsInsideTableButNotCell() && !IsTableTag(tagName) && tagName is not ("template" or "script" or "style"))
        {
            FosterParent(element);
        }
        else
        {
            if (_current == null)
            {
                _document.AppendChildUnchecked(element);
            }
            else if (!_bodyStarted && _openTemplates == 0 && IsHeadOnlyElement(tagName) && _headElement != null
                     && !_openElements.Contains(_headElement))
            {
                // "After head": meta/link/script/... seen after </head> still belong in the head.
                _headElement.AppendChildUnchecked(element);
            }
            else
            {
                _current.AppendChildUnchecked(element);
            }
        }

        if (!IsVoidElement(tagName))
        {
            _current = element;
            PushOpen(element);

            if (IsMarkerElement(tagName)) _activeFormattingElements.Add(Marker);

            if (IsFormattingElement(tagName))
            {
                // Noah's Ark clause: limit to 3 identical formatting elements
                int count = 0;
                for (int j = _activeFormattingElements.Count - 1; j >= 0; j--)
                {
                    var entry = _activeFormattingElements[j];
                    if (entry == Marker) break;
                    if (entry.TagName == tagName && AttributesEqual(entry.ReadAttributes, element.ReadAttributes))
                    {
                        count++;
                        if (count == 3)
                        {
                            _activeFormattingElements.RemoveAt(j);
                            break;
                        }
                    }
                }
                _activeFormattingElements.Add(element);
            }
        }
    }

    // Table-structure start tags: close whatever they implicitly end and open the implied
    // tbody/tr wrappers, so <table><td> yields table > tbody > tr > td and <td>a<td>b are siblings.
    private bool PrepareTableStart(string tag)
    {
        int table = _openElements.FindLastIndex(e => e.TagName == "table");
        if (table < 0) return false;

        // Still "in table" with foster-parented content open above the table structure (as in
        // <table><div><td>): clear the stack back to the table/section/row context first, as the
        // spec does, so the cell or row goes into the table instead of into the foster-parented div.
        if (IsInTableInsertionMode())
        {
            int context = _openElements.FindLastIndex(e => e.TagName is "table" or "tbody" or "thead" or "tfoot" or "tr" or "colgroup");
            if (context >= 0 && context < _openElements.Count - 1 && context + 1 > _fragmentFloor) PopOpenElementsTo(context + 1);
        }

        // "In caption": a table-structure start tag closes the caption (and everything opened inside
        // it, clearing its formatting marker) before it is processed, so a <td> after <caption><b>
        // lands in a row instead of inside the caption.
        int caption = _openElements.FindLastIndex(e => e.TagName == "caption" && e.Namespace == ElementNamespace.Html);
        if (caption > table)
        {
            if (caption <= _fragmentFloor) return false; // a "caption" fragment's context cannot be closed
            PopOpenElementsTo(caption);
        }

        if (tag is "caption" or "colgroup" or "thead" or "tbody" or "tfoot")
        {
            if (_openElements.Count > table + 1)
            {
                if (table + 1 <= _fragmentFloor) return false;
                PopOpenElementsTo(table + 1);
            }
            return true;
        }

        if (tag == "col")
        {
            // A <col> belongs to a column group directly under the table: it ends an open section,
            // row or cell and opens an implied <colgroup> unless one is the current node.
            if (_current?.TagName != "colgroup" || _openElements.Count != table + 2)
            {
                if (_openElements.Count > table + 1)
                {
                    if (table + 1 <= _fragmentFloor) return false;
                    PopOpenElementsTo(table + 1);
                }
                InsertImplied("colgroup");
            }
            return true;
        }

        string closes = tag == "tr" ? "tr" : "cell";
        for (int i = _openElements.Count - 1; i > table; i--)
        {
            string t = _openElements[i].TagName;
            if (closes == "tr" ? t == "tr" : t is "td" or "th")
            {
                if (i <= _fragmentFloor) return false; // the fragment's own row/cell is not on the stack in the spec
                PopOpenElementsTo(i);
                break;
            }
            if (t is "tbody" or "thead" or "tfoot") break;
        }

        // An open row whose cell/row was just closed stays; otherwise pop stray non-table content
        // (e.g. a caption or colgroup) back to the table level.
        if (_current is { TagName: not ("table" or "tbody" or "thead" or "tfoot" or "tr") } && _openElements.Count > table + 1
            && _current.TagName is "caption" or "colgroup")
        {
            if (table + 1 <= _fragmentFloor) return false;
            PopOpenElementsTo(table + 1);
        }

        if (_current?.TagName == "table") InsertImplied("tbody");
        if (tag is "td" or "th" && _current?.TagName is "tbody" or "thead" or "tfoot") InsertImplied("tr");
        return true;
    }

    // The nearest HTML <table> or <template> on the stack: which one decides how table tags behave.
    private int TableContextIndex()
    {
        if (_openTables == 0 && _openTemplates == 0) return -1;
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            var e = _openElements[i];
            if (e.Namespace == ElementNamespace.Html && e.TagName is "table" or "template") return i;
        }
        return -1;
    }

    private TemplateMode ModeOf(Element template)
    {
        for (int i = _templateModes.Count - 1; i >= 0; i--)
            if (ReferenceEquals(_templateModes[i].Template, template)) return _templateModes[i].Mode;
        return TemplateMode.Unset;
    }

    // The mode of the template the current node belongs to directly (not through a nested table).
    private TemplateMode CurrentTemplateMode() =>
        _current is { TagName: "template", Namespace: ElementNamespace.Html } t ? ModeOf(t) : TemplateMode.Unset;

    // "In template": a start tag inserted straight into a template whose mode is still open picks it.
    private TemplateMode SettleTemplateMode(string tag)
    {
        if (_current is not { TagName: "template", Namespace: ElementNamespace.Html } template) return TemplateMode.Unset;
        var mode = ModeOf(template);
        if (mode != TemplateMode.Unset || IsHeadOnlyElement(tag)) return mode;
        mode = tag switch
        {
            "caption" or "colgroup" or "tbody" or "tfoot" or "thead" => TemplateMode.Table,
            "col" => TemplateMode.ColumnGroup,
            "tr" => TemplateMode.TableBody,
            "td" or "th" => TemplateMode.Row,
            _ => TemplateMode.Body,
        };
        _templateModes.Add((template, mode));
        return mode;
    }

    // A table-structure start tag whose nearest table context is a <template>. Returns false when the
    // template's mode ignores the tag (a body template ignores them all, a row template takes only cells).
    private bool PrepareTemplateTableStart(int template, string tag)
    {
        var mode = ModeOf(_openElements[template]);
        switch (mode)
        {
            case TemplateMode.Table:
                // The template stands in for a <table>: sections and captions close what is open,
                // rows and cells get their implied wrappers.
                if (tag is "caption" or "colgroup" or "thead" or "tbody" or "tfoot")
                {
                    if (_openElements.Count > template + 1) PopOpenElementsTo(template + 1);
                    return true;
                }
                if (tag == "col")
                {
                    if (_openElements.Count > template + 1 && _current?.TagName != "colgroup") PopOpenElementsTo(template + 1);
                    if (_current == _openElements[template]) InsertImplied("colgroup");
                    return true;
                }
                CloseTableStructureAbove(template, tag);
                if (_current == _openElements[template]) InsertImplied("tbody");
                if (tag is "td" or "th" && _current?.TagName is "tbody" or "thead" or "tfoot") InsertImplied("tr");
                return true;
            case TemplateMode.TableBody:
                if (tag is not ("tr" or "td" or "th")) return false;
                CloseTableStructureAbove(template, tag);
                if (tag is "td" or "th" && _current == _openElements[template]) InsertImplied("tr");
                return true;
            case TemplateMode.Row:
                if (tag is not ("td" or "th")) return false;
                CloseTableStructureAbove(template, tag);
                return true;
            case TemplateMode.ColumnGroup:
                return tag == "col" && _current == _openElements[template];
            default:
                return false;
        }
    }

    // Closes the open row (for <tr>) or cell (for <td>/<th>) above `floor`, so siblings do not nest.
    private void CloseTableStructureAbove(int floor, string tag)
    {
        for (int i = _openElements.Count - 1; i > floor; i--)
        {
            string t = _openElements[i].TagName;
            if (tag == "tr" ? t == "tr" : t is "td" or "th") { PopOpenElementsTo(i); return; }
            if (t is "tbody" or "thead" or "tfoot" or "table" or "template") return;
        }
    }

    private void InsertImplied(string tag)
    {
        var element = AllocateElement(tag);
        _current!.AppendChildUnchecked(element);
        PushOpen(element);
        _current = element;
    }

    private void EnsureRoot()
    {
        if (_current != null) return;
        _current = AllocateElement("html");
        _document.AppendChildUnchecked(_current);
        PushOpen(_current);
    }

    // True when `current` hands this start tag to ordinary HTML processing (an integration point).
    private static bool TreatsAsHtml(Element current, string tagName) =>
        (ForeignContent.IsMathTextIntegrationPoint(current) && tagName is not ("mglyph" or "malignmark"))
        || ForeignContent.IsHtmlIntegrationPoint(current)
        || (current.Namespace == ElementNamespace.MathMl && current.TagName == "annotation-xml" && tagName == "svg");

    private void PopForeignToHtml()
    {
        while (_openElements.Count > 0)
        {
            var top = _openElements[^1];
            if (top.Namespace == ElementNamespace.Html || ForeignContent.IsHtmlIntegrationPoint(top)
                || ForeignContent.IsMathTextIntegrationPoint(top)) break;
            PopOpenElementsTo(_openElements.Count - 1);
        }
    }

    // Inline <svg>/<math>: elements keep their namespace, honour "/>" and are not subject to HTML's
    // implied-end-tag rules. Returns true when the tag was fully handled here.
    private bool HandleForeignStartTag(HtmlTokenizer tokenizer, HtmlToken token, string tagName)
    {
        bool inForeign = _current is { Namespace: not ElementNamespace.Html } cur && !TreatsAsHtml(cur, tagName);
        ElementNamespace ns;
        if (inForeign)
        {
            if (ForeignContent.IsBreakout(tagName) || (tagName == "font" && HasFontBreakoutAttribute(token.Value)))
            {
                PopForeignToHtml();
                return false;
            }
            ns = _current!.Namespace;
        }
        else if (tagName == "svg") ns = ElementNamespace.Svg;
        else if (tagName == "math") ns = ElementNamespace.MathMl;
        else return false;

        if (!inForeign) ReconstructActiveFormattingElements();

        var element = AllocateElement(ForeignContent.AdjustTagName(ns, tagName));
        element.Namespace = ns;
        ReadAttributes(tokenizer, token, element);
        ForeignContent.AdjustAttributes(element);

        if (_current == null) _document.AppendChildUnchecked(element);
        else _current.AppendChildUnchecked(element);

        if (!HtmlUtils.IsSelfClosingStartTag(token.Value))
        {
            _current = element;
            PushOpen(element);
        }
        return true;
    }

    private static bool HasFontBreakoutAttribute(ReadOnlySpan<char> tag) =>
        tag.Contains("color=", StringComparison.OrdinalIgnoreCase)
        || tag.Contains("face=", StringComparison.OrdinalIgnoreCase)
        || tag.Contains("size=", StringComparison.OrdinalIgnoreCase);

    private static bool IsHeadOnlyElement(string tag) =>
        tag is "title" or "base" or "basefont" or "bgsound" or "link" or "meta" or "style" or "script" or "noscript" or "template";

    // Pops everything above the root <html> so the next node becomes its child.
    private void PopToHtml()
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            if (_openElements[i].TagName != "html") continue;
            if (i + 1 < _openElements.Count) PopOpenElementsTo(i + 1);
            return;
        }
    }

    private void EnsureHead()
    {
        if (_headElement != null) return;
        PopToHtml();
        var head = AllocateElement("head");
        _headElement = head;
        _current?.AppendChildUnchecked(head);
        PushOpen(head);
        _current = head;
    }

    private void EnsureBody()
    {
        if (_bodyStarted) return;
        _bodyStarted = true;
        PopToHtml();
        if (_headElement == null)
        {
            _headElement = AllocateElement("head");
            _current?.AppendChildUnchecked(_headElement);
        }
        var body = AllocateElement("body");
        _current?.AppendChildUnchecked(body);
        PushOpen(body);
        _current = body;
    }

    private void MergeAttributes(Element target, ref HtmlTokenizer tokenizer, HtmlToken token)
    {
        var incoming = new AttributeCollection();
        tokenizer.GetAttributes(token, incoming, _interner);
        for (int i = 0; i < incoming.Count; i++)
        {
            var name = incoming.GetNameAt(i);
            if (!target.ReadAttributes.Contains(name))
                target.Attributes.Add(name, incoming.GetValueSpanAt(i));
        }
    }

    private static void CopyAttributes(Element source, Element target)
    {
        var from = source.ReadAttributes;
        if (from.Count == 0) return;
        var to = target.Attributes;
        for (int i = 0; i < from.Count; i++)
            to.Add(from.GetNameAt(i), from.GetValueSpanAt(i));
    }

    private void PushOpen(Element element)
    {
        _openElements.Add(element);
        TrackOpen(element.TagName, +1);
    }

    // Counters that let hot paths skip stack scans; a length switch keeps this to one compare per element.
    private void TrackOpen(string tag, int delta)
    {
        switch (tag.Length)
        {
            case 1: if (tag[0] == 'p') _openParagraphs += delta; break;
            case 3: if (tag == "pre") _openPre += delta; break;
            case 5: if (tag == "table") _openTables += delta; break;
            case 7: if (tag == "listing") _openPre += delta; break;
            case 8:
                if (tag == "template")
                {
                    _openTemplates += delta;
                    if (_openTemplates == 0) _templateModes.Clear();
                }
                break;
        }
    }

    private static bool IsMarkerElement(string tag) => tag.Length switch
    {
        2 => tag is "td" or "th",
        6 => tag is "object" or "applet",
        7 => tag is "caption" or "marquee",
        8 => tag == "template",
        _ => false,
    };

    // "Clear the list of active formatting elements up to the last marker."
    private void ClearFormattingToMarker()
    {
        int m = _activeFormattingElements.LastIndexOf(Marker);
        if (m >= 0) _activeFormattingElements.RemoveRange(m, _activeFormattingElements.Count - m);
    }

    private void RemoveOpenAt(int index)
    {
        string tag = _openElements[index].TagName;
        // Only HTML td/th/caption/... push a marker, so only they may clear to one: a MathML or SVG
        // element that happens to be called "th" must not wipe the enclosing cell's formatting marker.
        if (IsMarkerElement(tag) && _openElements[index].Namespace == ElementNamespace.Html) ClearFormattingToMarker();
        TrackOpen(tag, -1);
        _openElements.RemoveAt(index);
    }

    private void RemoveOpenRange(int index)
    {
        // Top-down, so nested scope markers are cleared innermost first.
        for (int i = _openElements.Count - 1; i >= index; i--)
        {
            string tag = _openElements[i].TagName;
            if (IsMarkerElement(tag) && _openElements[i].Namespace == ElementNamespace.Html) ClearFormattingToMarker();
            TrackOpen(tag, -1);
        }
        _openElements.RemoveRange(index, _openElements.Count - index);
    }

    private void PopOpenElementsTo(int index)
    {
        RemoveOpenRange(index);
        _current = _openElements.Count > 0 ? _openElements[^1] : null;
    }

    // "has a p element in button scope": search down the stack, giving up at a scope boundary.
    private void CloseParagraphInButtonScope()
    {
        if (_openParagraphs == 0) return;
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            var tag = _openElements[i].TagName;
            if (tag == "p") { PopOpenElementsTo(i); return; }
            if (tag is "html" or "table" or "td" or "th" or "caption" or "button" or "object" or "marquee" or "applet" or "template") return;
        }
    }

    // <li>, or <dd>/<dt>: close the nearest open sibling item, but never look past another
    // "special" element (a nested <ul>/<dl>/<table>, ...) other than address/div/p.
    private void CloseListItem(bool dtdd)
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            var tag = _openElements[i].TagName;
            if (dtdd ? tag is "dd" or "dt" : tag == "li") { PopOpenElementsTo(i); return; }
            if (IsSpecialElement(tag) && tag is not ("address" or "div" or "p")) return;
        }
    }

    private static bool AttributesEqual(AttributeCollection a, AttributeCollection b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!b.TryGetSpan(a.GetNameAt(i), out var other) || !other.SequenceEqual(a.GetValueSpanAt(i))) return false;
        }
        return true;
    }

    private void HandleEndTag(ReadOnlySpan<char> tagValue)
    {
        var tagNameSpan = HtmlUtils.ExtractTagName(tagValue);
        var tagName = _interner.InternLowercase(tagNameSpan);

        if (_current is { Namespace: not ElementNamespace.Html })
        {
            if (tagName is "br" or "p")
            {
                PopForeignToHtml();
            }
            else
            {
                for (int i = _openElements.Count - 1; i >= 0; i--)
                {
                    var el = _openElements[i];
                    if (el.Namespace == ElementNamespace.Html) break;   // hand the rest to HTML processing
                    if (string.Equals(el.TagName, tagName, StringComparison.OrdinalIgnoreCase))
                    {
                        PopOpenElementsTo(i);
                        return;
                    }
                    if (i == 0) return; // nothing matched inside foreign content: ignore the tag
                }
            }
        }

        // Content after </body> or </html> still belongs to the body, so these never pop anything.
        if (tagName is "body" or "html")
        {
            if (!_bodyStarted) { if (_current == null) EnsureRoot(); EnsureBody(); }
            return;
        }

        if (tagName == "p" && _openParagraphs == 0)
        {
            // A stray </p> behaves like <p></p> once the body exists; before that it is ignored.
            if (!_bodyStarted) return;
            var empty = AllocateElement("p");
            _current!.AppendChildUnchecked(empty);
            return;
        }

        if (tagName == "form" && _openTemplates == 0)
        {
            // Outside templates </form> closes the form the pointer names, wherever it sits on the
            // stack; elements opened inside it stay open (their later content stays in the form).
            var form = _formElement;
            _formElement = null;
            if (form == null) return;
            int at = _openElements.LastIndexOf(form);
            if (at <= _fragmentFloor) return; // not open, or a "form" fragment's own context
            for (int i = _openElements.Count - 1; i > at; i--)
                if (EndTagBlockedBy(_openElements[i], "form")) return;
            RemoveOpenAt(at);
            _current = _openElements.Count > 0 ? _openElements[^1] : null;
            return;
        }

        if (tagName == "br")
        {
            // </br> is treated as <br>.
            if (_current == null) EnsureRoot();
            EnsureBody();
            ReconstructActiveFormattingElements();
            _current!.AppendChildUnchecked(AllocateElement("br"));
            return;
        }

        // With no such entry in the formatting list (e.g. evicted by the Noah's Ark clause) the end
        // tag is handled like any other end tag below.
        if (IsFormattingElement(tagName) && RunAdoptionAgencyAlgorithm(tagName)) return;

        for (int i = _openElements.Count - 1; i > _fragmentFloor; i--)
        {
            var candidate = _openElements[i];
            bool isHeading = tagName.Length == 2 && tagName[0] == 'h' && tagName[1] is >= '1' and <= '6';
            if (candidate.TagName == tagName
                || (isHeading && candidate.Namespace == ElementNamespace.Html && candidate.TagName.Length == 2 && candidate.TagName[0] == 'h' && candidate.TagName[1] is >= '1' and <= '6')
                || (candidate.Namespace != ElementNamespace.Html && string.Equals(candidate.TagName, tagName, StringComparison.OrdinalIgnoreCase)))
            {
                RemoveOpenRange(i);
                _current = _openElements.Count > 0 ? _openElements[^1] : null;
                break;
            }
            if (EndTagBlockedBy(candidate, tagName)) break; // not in scope: the end tag is ignored
        }
    }

    // WHATWG "adoption agency algorithm" (13.2.6.4.7), minus scope/marker checks: this parser has no
    // scope markers, so the formatting-element lookup runs over the whole list.
    // "Has an element in scope": which open elements an end tag may not reach past.
    //  - block-level closers (div, ul, li, p, headings, ...) stop at the scope boundaries;
    //  - table-structure closers stop at table/html/template;
    //  - any other end tag (span, custom elements, ...) stops at any "special" element.
    private static bool EndTagBlockedBy(Element candidate, string endTag)
    {
        string t = candidate.TagName;
        if (candidate.Namespace != ElementNamespace.Html)
            return ForeignContent.IsHtmlIntegrationPoint(candidate) || ForeignContent.IsMathTextIntegrationPoint(candidate);
        // </template> pops everything opened inside the template, whatever it is.
        if (endTag == "template") return t == "html";
        if (t == "template") return true;

        switch (endTag)
        {
            case "td" or "th" or "tr" or "tbody" or "thead" or "tfoot" or "caption" or "colgroup":
                return t is "table" or "html";
            case "table":
                return t is "html";
            case "li":
                return t is "ol" or "ul" or "applet" or "caption" or "html" or "table" or "td" or "th" or "marquee" or "object";
            case "address" or "article" or "aside" or "blockquote" or "button" or "center" or "details" or "dialog" or "dir"
                or "div" or "dl" or "dd" or "dt" or "fieldset" or "figcaption" or "figure" or "footer" or "form" or "h1" or "h2" or "h3"
                or "h4" or "h5" or "h6" or "header" or "hgroup" or "listing" or "main" or "menu" or "nav" or "ol" or "p" or "pre"
                or "search" or "section" or "summary" or "ul":
                return t is "applet" or "caption" or "html" or "table" or "td" or "th" or "marquee" or "object";
            default:
                return IsSpecialElement(t);
        }
    }

    // Returns false only when the formatting list has no entry for `subject` at all.
    private bool RunAdoptionAgencyAlgorithm(string subject)
    {
        for (int outer = 0; outer < 8; outer++)
        {
            int fmtIdx = -1;
            for (int j = _activeFormattingElements.Count - 1; j >= 0; j--)
            {
                if (_activeFormattingElements[j] == Marker) break;
                if (_activeFormattingElements[j].TagName == subject) { fmtIdx = j; break; }
            }
            if (fmtIdx == -1) return outer > 0;

            var formattingElement = _activeFormattingElements[fmtIdx];
            int openIdx = _openElements.IndexOf(formattingElement);
            if (openIdx == -1)
            {
                _activeFormattingElements.RemoveAt(fmtIdx);
                return true;
            }

            // Not in scope (a table, cell, caption, object, template or foreign integration point
            // sits above it): the end tag is a parse error and is ignored.
            for (int j = openIdx + 1; j < _openElements.Count; j++)
                if (IsScopeBoundary(_openElements[j])) return true;

            // Furthest block: the special element closest to the formatting element, below it in the stack.
            int furthestIdx = -1;
            for (int j = openIdx + 1; j < _openElements.Count; j++)
            {
                if (IsSpecialElement(_openElements[j].TagName)) { furthestIdx = j; break; }
            }

            if (furthestIdx == -1)
            {
                PopOpenElementsTo(openIdx);
                _activeFormattingElements.RemoveAt(fmtIdx);
                return true;
            }

            var furthestBlock = _openElements[furthestIdx];
            var commonAncestor = _openElements[openIdx - 1];
            int bookmark = fmtIdx;

            var node = furthestBlock;
            var lastNode = furthestBlock;
            int nodeIdx = furthestIdx;
            int inner = 0;
            while (true)
            {
                inner++;
                nodeIdx--;
                node = _openElements[nodeIdx];
                if (node == formattingElement) break;

                int afeIdx = _activeFormattingElements.IndexOf(node);
                if (inner > 3 && afeIdx != -1)
                {
                    _activeFormattingElements.RemoveAt(afeIdx);
                    if (afeIdx < bookmark) bookmark--;
                    afeIdx = -1;
                }
                if (afeIdx == -1)
                {
                    RemoveOpenAt(nodeIdx);
                    continue;
                }

                var clone = AllocateElement(node.TagName);
                CopyAttributes(node, clone);
                _activeFormattingElements[afeIdx] = clone;
                _openElements[nodeIdx] = clone;
                node = clone;

                if (lastNode == furthestBlock) bookmark = afeIdx + 1;

                lastNode.Detach();
                node.AppendChildUnchecked(lastNode);
                lastNode = node;
            }

            lastNode.Detach();
            if (IsTableTag(commonAncestor.TagName) && commonAncestor.TagName is not ("td" or "th" or "caption"))
            {
                // Foster-parent relative to the nearest table on the stack.
                FosterParent(lastNode);
            }
            else
            {
                commonAncestor.AppendChildUnchecked(lastNode);
            }

            var newElement = AllocateElement(formattingElement.TagName);
            CopyAttributes(formattingElement, newElement);
            while (furthestBlock.FirstChild != null)
            {
                var child = furthestBlock.FirstChild;
                child.Detach();
                newElement.AppendChildUnchecked(child);
            }
            furthestBlock.AppendChildUnchecked(newElement);

            int oldFmt = _activeFormattingElements.IndexOf(formattingElement);
            _activeFormattingElements.RemoveAt(oldFmt);
            if (oldFmt < bookmark) bookmark--;
            _activeFormattingElements.Insert(Math.Min(bookmark, _activeFormattingElements.Count), newElement);

            RemoveOpenAt(_openElements.IndexOf(formattingElement));
            int below = _openElements.IndexOf(furthestBlock) + 1;
            _openElements.Insert(below, newElement);

            _current = _openElements[^1];
        }
        return true;
    }

    // The boundaries of the spec's default "has an element in scope".
    private static bool IsScopeBoundary(Element e) =>
        e.Namespace == ElementNamespace.Html
            ? e.TagName is "applet" or "caption" or "html" or "table" or "td" or "th" or "marquee" or "object" or "template"
            : ForeignContent.IsHtmlIntegrationPoint(e) || ForeignContent.IsMathTextIntegrationPoint(e)
              || e.TagName is "mi" or "mo" or "mn" or "ms" or "mtext" or "annotation-xml";

    private bool HasOpenSelect()
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            var e = _openElements[i];
            if (e.Namespace != ElementNamespace.Html) continue;
            if (e.TagName == "select") return true;
            if (e.TagName is "table" or "template" or "html") return false;
        }
        return false;
    }

    private static bool IsSpecialElement(string tag)
    {
        return tag is "address" or "area" or "article" or "aside" or "base" or "basefont" or "bgsound" or "blockquote" or "body" or "br" or "button" or "caption" or "center" or "col" or "colgroup" or "dd" or "details" or "dir" or "div" or "dl" or "dt" or "embed" or "fieldset" or "figcaption" or "figure" or "footer" or "form" or "frame" or "frameset" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "head" or "header" or "hgroup" or "hr" or "html" or "iframe" or "img" or "input" or "keygen" or "li" or "link" or "listing" or "main" or "marquee" or "menu" or "meta" or "nav" or "noembed" or "noframes" or "noscript" or "object" or "ol" or "p" or "param" or "plaintext" or "pre" or "script" or "section" or "select" or "source" or "style" or "summary" or "table" or "tbody" or "td" or "tfoot" or "th" or "thead" or "title" or "tr" or "track" or "ul" or "wbr" or "xmp";
    }

    private bool IsInsideTableButNotCell()
    {
        if (_current == null) return false;
        var tag = _current.TagName;
        return (tag == "table" || tag == "tbody" || tag == "tfoot" || tag == "thead" || tag == "tr");
    }

    // True when the nearest table-structure element on the stack is a table/section/row rather than
    // a cell or caption: everything above it was foster-parented, so the parser is still "in table".
    private bool IsInTableInsertionMode()
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            if (_openElements[i].Namespace != ElementNamespace.Html) continue; // e.g. a MathML <td>
            switch (_openElements[i].TagName)
            {
                case "table" or "tbody" or "thead" or "tfoot" or "tr" or "colgroup":
                    return true;
                case "td" or "th" or "caption" or "template" or "html":
                    return false;
            }
        }
        return false;
    }

    private void FosterParent(Node node)
    {
        for (int i = _openElements.Count - 1; i >= 0; i--)
        {
            // A template nearer than any table takes the node itself (its content is the table's stand-in).
            if (_openElements[i] is { TagName: "template", Namespace: ElementNamespace.Html } template)
            {
                template.AppendChildUnchecked(node);
                return;
            }
            if (_openElements[i].TagName == "table")
            {
                var table = _openElements[i];
                if (table.Parent != null)
                {
                    table.Parent.InsertBeforeUnchecked(node, table);
                }
                else
                {
                    _document.AppendChildUnchecked(node);
                }
                return;
            }
        }
        // No table on the stack: keep the node inside the document's body (or html) rather than
        // leaking it to the top level after </html>.
        (_openElements.Find(e => e.TagName == "body") ?? (_openElements.Count > 0 ? _openElements[0] : null))?.AppendChildUnchecked(node);
        if (node.Parent == null) _document.AppendChildUnchecked(node);
    }


    private void ReconstructActiveFormattingElements()
    {
        if (_activeFormattingElements.Count == 0 || _current is null) return;

        int idx = _activeFormattingElements.Count - 1;
        var entry = _activeFormattingElements[idx];
        if (entry == Marker || _openElements.Contains(entry)) return;

        while (idx > 0)
        {
            var prev = _activeFormattingElements[idx - 1];
            if (prev == Marker || _openElements.Contains(prev)) break;
            idx--;
        }

        while (idx < _activeFormattingElements.Count)
        {
            entry = _activeFormattingElements[idx];
            var newElement = AllocateElement(entry.TagName);
            CopyAttributes(entry, newElement);

            if (IsInsideTableButNotCell()) FosterParent(newElement);
            else _current.AppendChildUnchecked(newElement);
            _current = newElement;
            PushOpen(newElement);
            _activeFormattingElements[idx] = newElement;
            idx++;
        }
    }

    private static bool IsVoidElement(string tag) => HtmlUtils.IsVoidElement(tag);

    private static bool IsFormattingElement(string tag)
    {
        return tag is "a" or "b" or "big" or "code" or "em" or "font" or "i" or "nobr" or "s" or "small" or "strike" or "strong" or "tt" or "u";
    }

    /// <summary>Releases the arena (and, when pooling is enabled, returns the DOM nodes to the pool).</summary>
    public void Dispose() => _arena.Dispose();

    private static bool IsBlockElement(string tag)
    {
        return tag is "address" or "article" or "aside" or "blockquote" or "details" or "div" or "dl" or "fieldset" or "figcaption" or "figure" or "footer" or "form" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "header" or "hgroup" or "hr" or "main" or "menu" or "nav" or "ol" or "p" or "pre" or "section" or "table" or "ul"
            or "center" or "dir" or "dialog" or "listing" or "search" or "summary" or "xmp";
    }

    private static bool IsTableTag(string tag)
    {
        return tag is "table" or "tbody" or "thead" or "tfoot" or "tr" or "td" or "th" or "caption" or "colgroup" or "col";
    }

    // Reused for every tag: see AttributeCollection.AssignExact.
    private readonly AttributeCollection _attributeScratch = new();

    private void ReadAttributes(HtmlTokenizer tokenizer, HtmlToken token, Element element)
    {
        tokenizer.GetAttributes(token, _attributeScratch, _interner);
        if (_attributeScratch.Count > 0) element.Attributes.AssignExact(_attributeScratch);
    }

    private Element AllocateElement(string tagName)
    {
        var element = _arena.AllocateManaged<Element>();
        element.TagName = tagName;
        return element;
    }
}
