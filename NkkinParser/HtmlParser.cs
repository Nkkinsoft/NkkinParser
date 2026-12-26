using System.Buffers;
﻿using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace NkkinParser;

/// <summary>
/// Builds a DOM <see cref="Document"/> from HTML with the WHATWG tree-construction algorithm:
/// insertion modes, implied elements, the adoption agency algorithm, foster parenting, templates,
/// framesets and inline SVG/MathML, as in a browser.
/// </summary>
public sealed partial class HtmlParser : IDisposable
{
    private readonly string _input;
    /// <summary>The decoded source text being parsed.</summary>
    public string Input => _input;
    private readonly ArenaAllocator _arena;
    private readonly StringInterner _interner;
    private readonly Document _document;
    private bool _parsed;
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
        ReadOnlySpan<byte> preamble = DetectedEncoding.Preamble;
        if (!preamble.IsEmpty && data.StartsWith(preamble))
            data = data.Slice(preamble.Length);
        var input = DetectedEncoding.GetString(data);
        if (input.Length > 0 && input[0] == '\uFEFF') input = input.Substring(1);
        _input = input;
        _arena = new ArenaAllocator(enablePooling: enableNodePooling);
        _interner = new StringInterner(_arena);
        _document = _arena.AllocateManaged<Document>();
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

        _mode = Mode.Initial;
        Run();
        _document.IsQuirksMode = _quirks == Quirks.Full;
        if (_hasEdgeSpace) TrimBlockEdgeWhitespace(_document);
        if (_sawSelectedContent) FillSelectedContent(_document);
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

    internal static List<Node> ParseFragment(string html, string contextTagName, ElementNamespace contextNamespace, bool quirks = false)
    {
        using var parser = new HtmlParser(html ?? string.Empty);
        // The fragment algorithm takes the quirks mode of the context element's document.
        if (quirks) parser._quirks = Quirks.Full;
        return parser.ParseFragmentCore(contextTagName, contextNamespace);
    }

    private List<Node> ParseFragmentCore(string contextTagName, ElementNamespace ns)
    {
        _parsed = true;
        var result = new List<Node>();
        string context = ns == ElementNamespace.Html
            ? _interner.InternLowercase(contextTagName.AsSpan())
            : ForeignContent.AdjustTagName(ns, contextTagName.ToLowerInvariant());

        // Raw-text contexts: the tokenizer starts in a text state that no end tag can leave (no start
        // tag was seen, so none is "appropriate"), so the whole input is one text node.
        if (ns == ElementNamespace.Html && context is "script" or "style" or "xmp" or "iframe" or "noembed" or "noframes" or "plaintext" or "textarea" or "title")
        {
            string text = context is "textarea" or "title" ? HtmlEntityDecoder.Decode(_input.AsSpan()) : _input;
            if (text.Contains('\0')) text = text.Replace('\0', '\uFFFD');
            if (text.Length > 0) result.Add(new Text { Data = text });
            return result;
        }

        // The spec's fragment case: a lone <html> on the stack, the context element beside it (never
        // inserted), and the insertion mode the context implies.
        var root = AllocateElement("html");
        _document.AppendChildUnchecked(root);
        Push(root);
        _context = AllocateElement(context);
        _context.Namespace = ns;
        if (ns == ElementNamespace.Html && context == "template") _templateModes.Add(Mode.InTemplate);
        if (ns == ElementNamespace.Html && context == "form") _formElement = _context;
        ResetInsertionMode();
        // Text written straight into a pre/listing/textarea context keeps its whitespace too.
        bool verbatimContext = IsWhitespacePreserving(_context);
        if (verbatimContext) _openPre++;

        Run();
        if (_hasEdgeSpace && !verbatimContext) TrimBlockEdgeWhitespace(root);
        if (_sawSelectedContent) FillSelectedContent(root);

        for (var node = root.FirstChild; node != null; node = node.NextSibling) result.Add(node);
        foreach (var node in result) node.Detach();
        return result;
    }

    /// <summary>
    /// Reads <paramref name="stream"/>, parses it, and exposes the resulting tree as a lazy pre-order
    /// sequence. Reading is asynchronous; tree construction itself is synchronous.
    /// </summary>
    public static async IAsyncEnumerable<Node> ParseAsync(System.IO.Stream stream, [EnumeratorCancellation] System.Threading.CancellationToken cancellationToken = default)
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

    /// <summary>Releases the arena (and, when pooling is enabled, returns the DOM nodes to the pool).</summary>
    public void Dispose() => _arena.Dispose();

    // ---------------------------------------------------------------------------------------------
    // Tokens

    // A start or end tag. Attributes stay in the source and are read only when an element is created
    // (or a rule needs one), so ignored and end tags cost nothing.
    private struct Tag
    {
        public string Name;
        public int Start;   // offset of the '<' in _input; -1 for a tag the parser implies
        public int Length;
        public bool SelfClosing;
    }

    private static Tag Implied(string name) => new() { Name = name, Start = -1 };

    private Tag MakeTag(ReadOnlySpan<char> raw, bool start) => new()
    {
        Name = _interner.InternLowercase(HtmlUtils.ExtractTagName(raw)),
        Start = OffsetOf(raw),
        Length = raw.Length,
        SelfClosing = start && HtmlUtils.IsSelfClosingStartTag(raw),
    };

    // Token spans always point into _input, so their offset is a pointer difference.
    private int OffsetOf(ReadOnlySpan<char> span) =>
        (int)(Unsafe.ByteOffset(ref MemoryMarshal.GetReference(_input.AsSpan()), ref MemoryMarshal.GetReference(span)) / sizeof(char));

    private void ReadAttributes(in Tag tag, AttributeCollection target)
    {
        if (tag.Start < 0) return;
        var tokenizer = default(HtmlTokenizer);
        tokenizer.GetAttributes(new HtmlToken(HtmlTokenKind.TagStart, _input.AsSpan(tag.Start, tag.Length)), target, _interner);
    }

    private readonly AttributeCollection _attributeScratch = new();

    // A throwaway collection for rules that look at one attribute of a tag (input type, font color, ...).
    private AttributeCollection? _scratch;
    private AttributeCollection ScratchAttributes(in Tag tag)
    {
        _scratch ??= new AttributeCollection();
        _scratch.Clear();
        ReadAttributes(tag, _scratch);
        return _scratch;
    }

    // The tokenizer-driven loop shared by document and fragment parsing. The tokenizer never decides
    // on its own that an element's content is raw text; the tree builder asks for it after a start tag.
    private void Run()
    {
        var tokenizer = new HtmlTokenizer(_input.AsSpan()) { AllowRawText = false };
        while (true)
        {
            var adjusted = AdjustedCurrentNode;
            tokenizer.AllowCData = adjusted is not null && adjusted.Namespace != ElementNamespace.Html;
            var token = tokenizer.NextToken();
            bool skipNewline = _skipNewline;
            _skipNewline = false;

            switch (token.Kind)
            {
                case HtmlTokenKind.Text:
                {
                    var span = token.Value;
                    if (!skipNewline && CanInsertBodyTextDirectly() && !IsCData(span))
                    {
                        BodyCharacters(span);
                        break;
                    }
                    string text = IsCData(span) ? span.ToString() : HtmlEntityDecoder.Decode(span);
                    if (skipNewline) text = DropLeadingNewline(text);
                    if (text.Length > 0) ProcessCharacters(text);
                    break;
                }

                case HtmlTokenKind.RawText:
                    ProcessRawText(token.Value, skipNewline);
                    break;

                case HtmlTokenKind.TagStart:
                {
                    FlushTableText();
                    var tag = MakeTag(token.Value, start: true);
                    ProcessStartTag(ref tag);
                    if (_switchToPlaintext)
                    {
                        _switchToPlaintext = false;
                        tokenizer.SwitchToPlaintext();
                    }
                    else if (_switchToRawText is { } rawTextElement)
                    {
                        _switchToRawText = null;
                        tokenizer.SwitchToRawText(rawTextElement);
                    }
                    break;
                }

                case HtmlTokenKind.TagEnd:
                {
                    FlushTableText();
                    var tag = MakeTag(token.Value, start: false);
                    ProcessEndTag(ref tag);
                    break;
                }

                case HtmlTokenKind.Comment:
                    FlushTableText();
                    ProcessCommentToken(token.Value);
                    break;

                case HtmlTokenKind.Doctype:
                    FlushTableText();
                    ProcessDoctype(token.Value);
                    break;

                case HtmlTokenKind.Eof:
                    FlushTableText();
                    ProcessEof();
                    return;
            }
        }
    }

    // A text token that comes straight after "<![CDATA[" is a CDATA section (foreign content only):
    // its text is literal, no character references.
    private bool IsCData(ReadOnlySpan<char> span)
    {
        int offset = OffsetOf(span);
        return offset >= 9 && _input.AsSpan(offset - 9, 9).SequenceEqual("<![CDATA[");
    }

    private static string DropLeadingNewline(string text)
    {
        if (text.Length > 0 && text[0] == '\n') return text.Substring(1);
        if (text.Length > 1 && text[0] == '\r' && text[1] == '\n') return text.Substring(2);
        if (text.Length > 0 && text[0] == '\r') return text.Substring(1);
        return text;
    }

    // RawText tokens: the content of the element whose start tag just switched the tokenizer (script,
    // style, title, textarea, ...), or, after <plaintext>, the rest of the input.
    private void ProcessRawText(ReadOnlySpan<char> raw, bool skipNewline)
    {
        if (_mode != Mode.Text)
        {
            // <plaintext>: ordinary character tokens for the current insertion mode, kept verbatim.
            string chars = raw.ToString().Replace('\0', '�');
            if (skipNewline) chars = DropLeadingNewline(chars);
            if (chars.Length == 0) return;
            _verbatimText = true;
            ProcessCharacters(chars);
            _verbatimText = false;
            return;
        }

        var element = CurrentNode!;
        string content;
        switch (element.TagName)
        {
            case "textarea":
                // Escapable raw text: references decode, whitespace is literal form content.
                content = HtmlEntityDecoder.Decode(raw);
                if (skipNewline) content = DropLeadingNewline(content);
                break;
            case "title":
                content = TextNormalizer.NormalizeHtml(HtmlEntityDecoder.Decode(raw).AsSpan());
                break;
            default:
                // Script/style source is never altered.
                content = raw.ToString();
                break;
        }
        if (content.IndexOf('\0') >= 0) content = content.Replace('\0', '�');
        if (content.Length == 0) return;
        if (element.LastChild is Text last) { last.Data += content; return; }
        var text = _arena.AllocateManaged<Text>();
        text.Data = content;
        element.AppendChildUnchecked(text);
    }

    private void ProcessCommentToken(ReadOnlySpan<char> raw)
    {
        Node node;
        if (raw.StartsWith("<?"))
        {
            var pi = ReadProcessingInstruction(raw);
            if (pi is null) return;
            node = pi;
        }
        else
        {
            if (raw.SequenceEqual("</>")) return; // an end tag with no name is dropped entirely
            var comment = _arena.AllocateManaged<Comment>();
            comment.Data = ExtractCommentData(raw);
            node = comment;
        }
        // U+0000 in a comment or processing instruction becomes U+FFFD.
        if (node is Comment { Data: var data } c && data.Contains('\0')) c.Data = data.Replace('\0', '\uFFFD');
        else if (node is ProcessingInstruction { Data: var piData } pi && piData.Contains('\0')) pi.Data = piData.Replace('\0', '\uFFFD');
        InsertCommentNode(node);
    }

    // "<?target data>" (the tokenizer stops at the first '>'). Returns a ProcessingInstruction, a Comment
    // for a disallowed or invalid target, or null for one cut off by the end of the input.
    private Node? ReadProcessingInstruction(ReadOnlySpan<char> raw)
    {
        var body = raw.Slice(2);
        bool closed = body.EndsWith('>');
        if (closed) body = body.Slice(0, body.Length - 1);

        if (body.Length == 0 && !closed) return null;
        bool validStart = body.Length > 0 && (char.IsAsciiLetter(body[0]) || body[0] == '_');
        int end = 0;
        if (validStart)
        {
            while (end < body.Length && (char.IsAsciiLetterOrDigit(body[end]) || body[end] is '-' or '_')) end++;
            if (end == body.Length && !closed) return null; // EOF in the target
            if (end < body.Length && !(HtmlUtils.IsHtmlSpace(body[end]) || body[end] == '?')) validStart = false;
        }
        var target = body.Slice(0, end);
        if (!validStart || target.Equals("xml", StringComparison.OrdinalIgnoreCase) || target.Equals("xml-stylesheet", StringComparison.OrdinalIgnoreCase))
        {
            var comment = _arena.AllocateManaged<Comment>();
            comment.Data = string.Concat("?", body);
            return comment;
        }
        if (!closed) return null; // EOF in the data

        var data = body.Slice(end);
        int skip = 0;
        while (skip < data.Length && HtmlUtils.IsHtmlSpace(data[skip])) skip++;
        data = data.Slice(skip);
        if (data.EndsWith('?')) data = data.Slice(0, data.Length - 1);

        var pi = _arena.AllocateManaged<ProcessingInstruction>();
        pi.Target = target.ToString();
        pi.Data = data.ToString();
        return pi;
    }

    // The comment token spans the whole construct ("<!--x-->", "<!x>", "<?x>", "</1>"); the node keeps
    // only the data between the delimiters, so serialization does not double them.
    private static string ExtractCommentData(ReadOnlySpan<char> raw)
    {
        if (raw.StartsWith("<!--", StringComparison.Ordinal))
        {
            var body = raw.Slice(4);
            if (body.SequenceEqual(">") || body.SequenceEqual("->")) return string.Empty; // "<!-->" and "<!--->"
            if (body.EndsWith("--!>", StringComparison.Ordinal)) body = body.Slice(0, body.Length - 4);
            else if (body.EndsWith("-->", StringComparison.Ordinal)) body = body.Slice(0, body.Length - 3);
            // Cut off by the end of the input: a partial "--", "--!" or "-" closer is not data.
            else if (body.EndsWith("--!", StringComparison.Ordinal)) body = body.Slice(0, body.Length - 3);
            else if (body.EndsWith("--", StringComparison.Ordinal)) body = body.Slice(0, body.Length - 2);
            else if (body.EndsWith("-", StringComparison.Ordinal)) body = body.Slice(0, body.Length - 1);
            return body.ToString();
        }

        // Bogus comment: "<!x>" keeps "x", "<?x>" keeps "?x", "</1>" keeps "1".
        var inner = raw.StartsWith("</", StringComparison.Ordinal) ? raw.Slice(2) : raw.Slice(1);
        if (inner.EndsWith(">", StringComparison.Ordinal)) inner = inner.Slice(0, inner.Length - 1);
        if (inner.Length > 0 && inner[0] == '!') inner = inner.Slice(1);
        return inner.ToString();
    }

    // ---------------------------------------------------------------------------------------------
    // DOCTYPE

    private void ProcessDoctype(ReadOnlySpan<char> raw)
    {
        if (_mode != Mode.Initial) return; // a DOCTYPE anywhere else is a parse error and is ignored

        ReadDoctype(raw, _interner, out var name, out var publicId, out var systemId, out bool forceQuirks);
        var doctype = _arena.AllocateManaged<Doctype>();
        doctype.Name = name;
        doctype.PublicId = publicId ?? string.Empty;
        doctype.SystemId = systemId ?? string.Empty;
        _document.AppendChildUnchecked(doctype);

        if (_context is null) _quirks = QuirksFor(name, publicId, systemId, forceQuirks);
        _mode = Mode.BeforeHtml;
    }

    // Used by HtmlStreamQuery, which follows the tree without a parser of its own: whether a DOCTYPE
    // token (its text from "<!DOCTYPE" up to the first '>') puts the document in full quirks mode.
    internal static bool DoctypeIsFullQuirks(ReadOnlySpan<char> raw)
    {
        ReadDoctype(raw, interner: null, out var name, out var publicId, out var systemId, out bool forceQuirks);
        return QuirksFor(name, publicId, systemId, forceQuirks) == Quirks.Full;
    }

    // The DOCTYPE states of the tokenizer, run over the token's text ("<!DOCTYPE" up to the first '>').
    // Identifiers are null when missing.
    private static void ReadDoctype(ReadOnlySpan<char> raw, StringInterner? interner, out string name, out string? publicId, out string? systemId, out bool forceQuirks)
    {
        name = string.Empty;
        publicId = null;
        systemId = null;
        bool closed = raw.EndsWith('>');
        var s = raw.Slice("<!DOCTYPE".Length, raw.Length - "<!DOCTYPE".Length - (closed ? 1 : 0));
        forceQuirks = !closed;

        int i = SkipSpace(s, 0);
        if (i == s.Length) { forceQuirks = true; return; } // missing name
        int start = i;
        while (i < s.Length && !HtmlUtils.IsHtmlSpace(s[i])) i++;
        var rawName = s.Slice(start, i - start);
        if (interner is not null)
        {
            name = rawName.IndexOf('\0') >= 0
                ? interner.InternLowercase(rawName.ToString().Replace('\0', '\uFFFD').AsSpan())
                : interner.InternLowercase(rawName);
        }
        else if (rawName.Equals("html", StringComparison.OrdinalIgnoreCase))
        {
            name = "html";
        }
        else
        {
            name = rawName.IndexOf('\0') >= 0
                ? rawName.ToString().Replace('\0', '\uFFFD').ToLowerInvariant()
                : rawName.ToString().ToLowerInvariant();
        }

        i = SkipSpace(s, i);
        if (i == s.Length) return;
        var keyword = s.Slice(i);
        bool isPublic = keyword.Length >= 6 && keyword.Slice(0, 6).Equals("PUBLIC", StringComparison.OrdinalIgnoreCase);
        bool isSystem = !isPublic && keyword.Length >= 6 && keyword.Slice(0, 6).Equals("SYSTEM", StringComparison.OrdinalIgnoreCase);
        if (!isPublic && !isSystem) { forceQuirks = true; return; } // bogus DOCTYPE
        i += 6;

        i = SkipSpace(s, i);
        if (i == s.Length || s[i] is not ('"' or '\'')) { forceQuirks = true; return; }
        string? first = ReadQuoted(s, ref i, ref forceQuirks);
        if (isSystem)
        {
            systemId = first;
            return; // anything after the system identifier is ignored
        }
        publicId = first;
        if (forceQuirks) return;

        i = SkipSpace(s, i);
        if (i == s.Length) return;
        if (s[i] is not ('"' or '\'')) { forceQuirks = true; return; }
        systemId = ReadQuoted(s, ref i, ref forceQuirks);
    }

    private static int SkipSpace(ReadOnlySpan<char> s, int i)
    {
        while (i < s.Length && HtmlUtils.IsHtmlSpace(s[i])) i++;
        return i;
    }

    // A quoted identifier; one cut short by '>' (the token's end) or the input's end forces quirks mode.
    private static string ReadQuoted(ReadOnlySpan<char> s, ref int i, ref bool forceQuirks)
    {
        char quote = s[i++];
        int end = s.Slice(i).IndexOf(quote);
        string value;
        if (end < 0)
        {
            value = s.Slice(i).ToString();
            i = s.Length;
            forceQuirks = true;
        }
        else
        {
            value = s.Slice(i, end).ToString();
            i += end + 1;
        }
        return value.IndexOf('\0') >= 0 ? value.Replace('\0', '�') : value;
    }

    private static Quirks QuirksFor(string name, string? publicId, string? systemId, bool forceQuirks)
    {
        if (forceQuirks || name != "html") return Quirks.Full;
        if (publicId is not null)
        {
            if (publicId.Equals("-//W3O//DTD W3 HTML Strict 3.0//EN//", StringComparison.OrdinalIgnoreCase)
                || publicId.Equals("-/W3C/DTD HTML 4.0 Transitional/EN", StringComparison.OrdinalIgnoreCase)
                || publicId.Equals("HTML", StringComparison.OrdinalIgnoreCase))
                return Quirks.Full;
            foreach (var prefix in QuirkyPublicIdPrefixes)
                if (publicId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return Quirks.Full;
        }
        if (systemId is not null && systemId.Equals("http://www.ibm.com/data/dtd/v11/ibmxhtml1-transitional.dtd", StringComparison.OrdinalIgnoreCase))
            return Quirks.Full;
        if (publicId is not null)
        {
            bool html401 = publicId.StartsWith("-//W3C//DTD HTML 4.01 Frameset//", StringComparison.OrdinalIgnoreCase)
                || publicId.StartsWith("-//W3C//DTD HTML 4.01 Transitional//", StringComparison.OrdinalIgnoreCase);
            if (html401 && systemId is null) return Quirks.Full;
            if (html401) return Quirks.Limited;
            if (publicId.StartsWith("-//W3C//DTD XHTML 1.0 Frameset//", StringComparison.OrdinalIgnoreCase)
                || publicId.StartsWith("-//W3C//DTD XHTML 1.0 Transitional//", StringComparison.OrdinalIgnoreCase))
                return Quirks.Limited;
        }
        return Quirks.None;
    }

    private static readonly string[] QuirkyPublicIdPrefixes =
    [
        "+//Silmaril//dtd html Pro v0r11 19970101//", "-//AS//DTD HTML 3.0 asWedit + extensions//",
        "-//AdvaSoft Ltd//DTD HTML 3.0 asWedit + extensions//", "-//IETF//DTD HTML 2.0 Level 1//",
        "-//IETF//DTD HTML 2.0 Level 2//", "-//IETF//DTD HTML 2.0 Strict Level 1//", "-//IETF//DTD HTML 2.0 Strict Level 2//",
        "-//IETF//DTD HTML 2.0 Strict//", "-//IETF//DTD HTML 2.0//", "-//IETF//DTD HTML 2.1E//", "-//IETF//DTD HTML 3.0//",
        "-//IETF//DTD HTML 3.2 Final//", "-//IETF//DTD HTML 3.2//", "-//IETF//DTD HTML 3//", "-//IETF//DTD HTML Level 0//",
        "-//IETF//DTD HTML Level 1//", "-//IETF//DTD HTML Level 2//", "-//IETF//DTD HTML Level 3//",
        "-//IETF//DTD HTML Strict Level 0//", "-//IETF//DTD HTML Strict Level 1//", "-//IETF//DTD HTML Strict Level 2//",
        "-//IETF//DTD HTML Strict Level 3//", "-//IETF//DTD HTML Strict//", "-//IETF//DTD HTML//",
        "-//Metrius//DTD Metrius Presentational//", "-//Microsoft//DTD Internet Explorer 2.0 HTML Strict//",
        "-//Microsoft//DTD Internet Explorer 2.0 HTML//", "-//Microsoft//DTD Internet Explorer 2.0 Tables//",
        "-//Microsoft//DTD Internet Explorer 3.0 HTML Strict//", "-//Microsoft//DTD Internet Explorer 3.0 HTML//",
        "-//Microsoft//DTD Internet Explorer 3.0 Tables//", "-//Netscape Comm. Corp.//DTD HTML//",
        "-//Netscape Comm. Corp.//DTD Strict HTML//", "-//O'Reilly and Associates//DTD HTML 2.0//",
        "-//O'Reilly and Associates//DTD HTML Extended 1.0//", "-//O'Reilly and Associates//DTD HTML Extended Relaxed 1.0//",
        "-//SQ//DTD HTML 2.0 HoTMetaL + extensions//",
        "-//SoftQuad Software//DTD HoTMetaL PRO 6.0::19990601::extensions to HTML 4.0//",
        "-//SoftQuad//DTD HoTMetaL PRO 4.0::19971010::extensions to HTML 4.0//", "-//Spyglass//DTD HTML 2.0 Extended//",
        "-//Sun Microsystems Corp.//DTD HotJava HTML//", "-//Sun Microsystems Corp.//DTD HotJava Strict HTML//",
        "-//W3C//DTD HTML 3 1995-03-24//", "-//W3C//DTD HTML 3.2 Draft//", "-//W3C//DTD HTML 3.2 Final//",
        "-//W3C//DTD HTML 3.2//", "-//W3C//DTD HTML 3.2S Draft//", "-//W3C//DTD HTML 4.0 Frameset//",
        "-//W3C//DTD HTML 4.0 Transitional//", "-//W3C//DTD HTML Experimental 19960712//",
        "-//W3C//DTD HTML Experimental 970421//", "-//W3C//DTD W3 HTML//", "-//W3O//DTD W3 HTML 3.0//",
        "-//WebTechs//DTD Mozilla HTML 2.0//", "-//WebTechs//DTD Mozilla HTML//",
    ];

    // ---------------------------------------------------------------------------------------------
    // Text and the whitespace model
    //
    // Text keeps one collapsed space at inline boundaries ("Hello <b>world</b>" -> "Hello world"):
    // runs of whitespace collapse to one space, a whitespace-only run survives only after inline
    // content, and TrimBlockEdgeWhitespace drops the edge spaces that end up at a block boundary.
    // Text under pre/listing/textarea/plaintext keeps its whitespace exactly.

    private void InsertCharacters(string text)
    {
        if (_verbatimText || _openPre > 0)
        {
            var (parent, before) = AppropriatePlace(null);
            if (parent is Document) return; // text is never a child of the document
            Node? previous = before is null ? parent.LastChild : before.PreviousSibling;
            if (previous is Text verbatim) verbatim.Data += text;
            else InsertText(parent, before, text);
            return;
        }
        InsertCollapsedText(text.AsSpan(), text);
    }

    // Inserts text with its whitespace runs collapsed to one space each. The edge spaces stay (see
    // TrimBlockEdgeWhitespace), a whitespace-only run survives only after inline content, and text that
    // lands after a text node merges into it. `source`, when given, is a string holding `text`; it becomes
    // the node's data as is when nothing needs collapsing, so that case allocates nothing.
    // `scratch`, when at least as long as `text`, is collapsed into instead of a new buffer; it may be the
    // same memory as `text`.
    [SkipLocalsInit]
    private void InsertCollapsedText(ReadOnlySpan<char> text, string? source, Span<char> scratch = default)
    {
        var (parent, before) = AppropriatePlace(null);
        if (parent is Document) return; // text is never a child of the document
        Node? previous = before is null ? parent.LastChild : before.PreviousSibling;

        if (TextNormalizer.IsHtmlWhitespaceOnly(text))
        {
            if (previous is Text t)
            {
                if (t.Data.Length > 0 && !HtmlUtils.IsHtmlSpace(t.Data[^1]))
                {
                    t.Data += " ";
                    _hasEdgeSpace = true;
                }
            }
            else if ((previous is Element e && IsInlineElement(e.TagName))
                     || (previous is null && parent is Element { } inline && IsInlineElement(inline.TagName)))
            {
                // "x<i> </i>y": the space may sit between inline content; TrimBlockEdgeWhitespace decides.
                InsertText(parent, before, " ");
                _hasEdgeSpace = true;
            }
            return;
        }

        bool lead = HtmlUtils.IsHtmlSpace(text[0]);
        bool trail = HtmlUtils.IsHtmlSpace(text[^1]);
        if (lead || trail) _hasEdgeSpace = true;

        Text? merge = previous as Text;
        if (merge is null && source is not null && TextNormalizer.IsCollapsedHtml(text))
        {
            InsertText(parent, before, source);
            return;
        }

        // One pass, one string: the collapsed text with its edge spaces.
        char[]? rented = null;
        Span<char> buffer = scratch.Length >= text.Length ? scratch
            : text.Length <= 1024 ? stackalloc char[1024] : (rented = ArrayPool<char>.Shared.Rent(text.Length));
        try
        {
            ReadOnlySpan<char> collapsed = buffer.Slice(0, TextNormalizer.CollapseHtmlWhitespace(text, buffer));
            if (merge is not null)
            {
                string data = merge.Data;
                if (lead && data.Length > 0 && HtmlUtils.IsHtmlSpace(data[^1])) collapsed = collapsed.Slice(1);
                merge.Data = string.Concat(data, collapsed);
                return;
            }
            InsertText(parent, before, new string(collapsed));
        }
        finally
        {
            if (rented != null) ArrayPool<char>.Shared.Return(rented);
        }
    }

    private void InsertText(Node parent, Node? before, string data)
    {
        var text = _arena.AllocateManaged<Text>();
        text.Data = data;
        InsertAt(parent, before, text);
    }

    // Removes the edge spaces InsertCharacters kept where they end up at a block boundary, looking
    // through inline elements as a browser lays the line out: "<b>Note: </b>text" keeps its space,
    // "<p><b> x</b>" and "<div>x </div>" lose theirs, and of two spaces that meet across an inline
    // boundary ("a <b> b</b>") only the first stays. Iterative, like all tree walks.
    private static void TrimBlockEdgeWhitespace(Node root)
    {
        // One document-order walk. `previous` is the content just before the current node on the same
        // line: the nearest non-empty text or childless inline element, reached through inline elements
        // (comments are looked through), or null at a block boundary (entering or leaving a non-inline
        // element). Keeping it as the walk goes, rather than searching backwards from each text node,
        // keeps the pass linear when many edge spaces are dropped in a row (<i> <i> <i> ...).
        // A run of space-only text nodes (<b> </b><b> </b>...) all look ahead to the same content, so
        // the forward scan of the first one hands its answer to the rest instead of each rescanning the run.
        var lookahead = new InlineLookahead();
        Node? previous = null;
        Node? node = root.FirstChild;
        while (node is not null)
        {
            Node? next = node.NextSibling;
            Node? parent = node.Parent;
            Node? child = null;

            if (node is Element element)
            {
                bool inline = IsInlineElement(element.TagName);
                if (!inline) previous = null;
                // Whitespace-preserving elements (pre, textarea, script, ...) are never inline, and their text is kept as is.
                if (!IsWhitespacePreserving(element) && element.FirstChild is { } first) child = first;
                else if (inline) previous = element; // a childless inline element (img, input, an empty span)
            }
            else if (node is Text t && parent is Element)
            {
                var data = t.Data;
                if (data.Length > 0)
                {
                    bool startEdge = data[0] == ' ' && (previous is null || (previous is Text bt && bt.Data[^1] == ' '));
                    bool endEdge = data[^1] == ' ' && lookahead.NextInlineContent(t) is null;
                    if (startEdge || endEdge)
                    {
                        int s = startEdge ? 1 : 0;
                        int e = Math.Max(s, data.Length - (endEdge ? 1 : 0));
                        data = data.Substring(s, e - s);
                        if (data.Length == 0) t.Detach();
                        else t.Data = data;
                    }
                    if (data.Length > 0) previous = t;
                }
            }

            if (child is not null)
            {
                node = child;
                continue;
            }

            // Leave the node, then every ancestor that has no next sibling, up to the root.
            node = next;
            while (node is null && parent is not null && !ReferenceEquals(parent, root))
            {
                if (parent is Element left)
                {
                    if (!IsInlineElement(left.TagName)) previous = null;
                    else if (left.FirstChild is null) previous = left; // its text was all dropped
                }
                node = parent.NextSibling;
                parent = parent.Parent;
            }
        }
    }

    // The content just after `node` on the same line, the forward counterpart of `previous` in
    // TrimBlockEdgeWhitespace. A space-only text node
    // is looked through too: it has not been trimmed yet, and it keeps its space only when content follows.
    //
    // The answer for a node equals the answer for the first space-only text node its scan passes (the
    // scan simply carries on from there), so one scan answers for every space-only text node it passes.
    // TrimBlockEdgeWhitespace asks in document order and only changes nodes before the one it asks
    // about, so those answers stay valid until the pass reaches each of those nodes.
    private sealed class InlineLookahead
    {
        // How many of the space-only text nodes the last scan passed have not been asked about yet, and
        // what that scan found. The scan visits every node between its start and where it stops, so the
        // text nodes the pass asks about next are exactly those, in the same order.
        private int _remaining;
        private Node? _result;

        public Node? NextInlineContent(Text node)
        {
            if (_remaining > 0)
            {
                _remaining--;
                if (node.Data.AsSpan().IndexOfAnyExcept(' ') < 0) return _result;
                _remaining = 0; // not a node the scan passed: scan from it instead
            }

            Node n = node;
            while (true)
            {
                Node? sibling = n.NextSibling;
                if (sibling is null)
                {
                    if (n.Parent is Element { } parent && IsInlineElement(parent.TagName)) { n = parent; continue; }
                    return _result = null;
                }
                n = sibling;
                while (true)
                {
                    if (n is Text text)
                    {
                        if (text.Data.AsSpan().IndexOfAnyExcept(' ') >= 0) return _result = text;
                        if (text.Data.Length > 0) _remaining++; // an empty one is never asked about
                        break;
                    }
                    if (n is Element element)
                    {
                        if (!IsInlineElement(element.TagName)) return _result = null;
                        if (element.FirstChild is not { } first) return _result = element;
                        n = first;
                        continue;
                    }
                    break;
                }
            }
        }
    }

    private static bool IsWhitespacePreserving(Element e) =>
        e.Namespace == ElementNamespace.Html && e.TagName is "script" or "style" or "textarea" or "pre" or "listing" or "xmp" or "plaintext";

    private static bool IsInlineElement(string tag) =>
        tag is "a" or "abbr" or "b" or "bdi" or "bdo" or "big" or "button" or "cite" or "code" or "data" or "del"
            or "dfn" or "em" or "font" or "i" or "img" or "input" or "ins" or "kbd" or "label" or "mark" or "q"
            or "s" or "samp" or "select" or "small" or "span" or "strike" or "strong" or "sub" or "sup" or "time"
            or "tt" or "u" or "var" or "nobr";

    // ---------------------------------------------------------------------------------------------
    // Nodes and the stack of open elements

    private Element AllocateElement(string tagName)
    {
        var element = _arena.AllocateManaged<Element>();
        element.TagName = tagName;
        return element;
    }

    private Element CreateElement(in Tag tag, ElementNamespace ns)
    {
        var element = AllocateElement(ns == ElementNamespace.Html ? tag.Name : ForeignContent.AdjustTagName(ns, tag.Name));
        element.Namespace = ns;
        // Read into one reused collection, then copy out at the exact size (or not at all).
        _attributeScratch.Clear();
        ReadAttributes(tag, _attributeScratch);
        if (_attributeScratch.Count > 0) element.Attributes.AssignExact(_attributeScratch);
        if (ns != ElementNamespace.Html) ForeignContent.AdjustAttributes(element);
        return element;
    }

    private Element? CurrentNode => _openElements.Count > 0 ? _openElements[^1] : null;

    // The fragment's context element stands in for the lone <html> at the bottom of the stack.
    private Element? AdjustedCurrentNode => _context is not null && _openElements.Count == 1 ? _context : CurrentNode;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsHtml(Element e, string name) => e.Namespace == ElementNamespace.Html && e.TagName == name;

    private bool CurrentIs(string name) => CurrentNode is { } c && IsHtml(c, name);

    private void Push(Element element)
    {
        _openElements.Add(element);
        Track(element, +1);
    }

    private void Pop()
    {
        var element = _openElements[^1];
        _openElements.RemoveAt(_openElements.Count - 1);
        Track(element, -1);
    }

    private void RemoveFromStack(Element element)
    {
        int index = _openElements.LastIndexOf(element);
        if (index < 0) return;
        _openElements.RemoveAt(index);
        Track(element, -1);
    }

    // Pops until an HTML element named `name` has been popped.
    private void PopUntil(string name)
    {
        while (_openElements.Count > 0)
        {
            var element = _openElements[^1];
            Pop();
            if (IsHtml(element, name)) return;
        }
    }

    // Counters that let hot paths skip stack scans; a length switch keeps this to one compare per element.
    private void Track(Element element, int delta)
    {
        if (element.Namespace != ElementNamespace.Html) return;
        string tag = element.TagName;
        switch (tag.Length)
        {
            case 1: if (tag[0] == 'p') _openParagraphs += delta; break;
            case 3: if (tag == "pre") _openPre += delta; break;
            case 7: if (tag == "listing") _openPre += delta; break;
            case 8: if (tag == "template") _openTemplates += delta; break;
        }
    }

    // "The appropriate place for inserting a node", with foster parenting: while it is on, a node meant
    // for a table, section or row goes in front of the table instead (or into a nearer template).
    private (Node Parent, Node? Before) AppropriatePlace(Element? overrideTarget)
    {
        var target = overrideTarget ?? CurrentNode!;
        if (_fosterParenting && target.Namespace == ElementNamespace.Html && target.TagName is "table" or "tbody" or "tfoot" or "thead" or "tr")
        {
            int lastTemplate = -1, lastTable = -1;
            for (int i = _openElements.Count - 1; i >= 0 && (lastTemplate < 0 || lastTable < 0); i--)
            {
                var e = _openElements[i];
                if (e.Namespace != ElementNamespace.Html) continue;
                if (lastTemplate < 0 && e.TagName == "template") lastTemplate = i;
                else if (lastTable < 0 && e.TagName == "table") lastTable = i;
            }
            if (lastTemplate >= 0 && (lastTable < 0 || lastTemplate > lastTable)) return (_openElements[lastTemplate], null);
            if (lastTable < 0) return (_openElements[0], null);
            var table = _openElements[lastTable];
            if (table.Parent is { } parent) return (parent, table);
            return (_openElements[lastTable - 1], null);
        }
        return (target, null);
    }

    private static void InsertAt(Node parent, Node? before, Node node)
    {
        if (before is null) parent.AppendChildUnchecked(node);
        else parent.InsertBeforeUnchecked(node, before);
    }

    private Element InsertElement(Element element)
    {
        var (parent, before) = AppropriatePlace(null);
        InsertAt(parent, before, element);
        Push(element);
        return element;
    }

    private Element InsertHtmlElement(in Tag tag) => InsertElement(CreateElement(tag, ElementNamespace.Html));

    private Element InsertImplied(string name) => InsertElement(AllocateElement(name));

    private Element InsertForeignElement(in Tag tag, ElementNamespace ns) => InsertElement(CreateElement(tag, ns));

    private void InsertCommentNode(Node node)
    {
        switch (_mode)
        {
            case Mode.Initial:
            case Mode.BeforeHtml:
            case Mode.AfterAfterBody:
            case Mode.AfterAfterFrameset:
                _document.AppendChildUnchecked(node);
                return;
            case Mode.AfterBody:
                _openElements[0].AppendChildUnchecked(node);
                return;
            default:
                if (_openElements.Count == 0) { _document.AppendChildUnchecked(node); return; }
                var (parent, before) = AppropriatePlace(null);
                InsertAt(parent, before, node);
                return;
        }
    }

    private void MergeAttributes(Element target, in Tag tag)
    {
        var incoming = ScratchAttributes(tag);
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

    private static bool AttributesEqual(AttributeCollection a, AttributeCollection b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
        {
            if (!b.TryGetSpan(a.GetNameAt(i), out var other) || !other.SequenceEqual(a.GetValueSpanAt(i))) return false;
        }
        return true;
    }
}
