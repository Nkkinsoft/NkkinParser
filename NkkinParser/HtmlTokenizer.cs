using System.Buffers;
using System.Runtime.CompilerServices;

namespace NkkinParser;

/// <summary>A forward-only, allocation-free tokenizer over a span of HTML text.</summary>
public ref struct HtmlTokenizer
{
    private readonly ReadOnlySpan<char> _source;
    private int _position;

    // Raw-text element content (see ConsumeRawText) is captured while producing that element's
    // TagStart token, but can't be returned from the same NextToken() call - it's held here and
    // emitted as a RawText token on the very next call instead.
    private ReadOnlySpan<char> _pendingRawText;
    private bool _hasPendingRawText;

    /// <summary>Creates a tokenizer positioned at the start of <paramref name="source"/>.</summary>
    public HtmlTokenizer(ReadOnlySpan<char> source)
    {
        _source = source;
        _position = 0;
        _pendingRawText = default;
        _hasPendingRawText = false;
    }

    /// <summary>The current offset into the input.</summary>
    public int Position => _position;

    /// <summary>True while inside SVG/MathML content, where <c><![CDATA[ ... ]]></c> is a real text section rather than a bogus comment.</summary>
    internal bool AllowCData { get; set; }
    internal bool AllowRawText { get; set; } = true;

    // Tree construction decides when an element's content is raw text (a <title> inside <svg> is
    // markup, a <noframes> after a frameset is not). With AllowRawText off, the parser calls these
    // right after the start tag instead; the content then comes back as the next RawText token.
    internal void SwitchToRawText(ReadOnlySpan<char> tagName) => ConsumeRawText(tagName);

    // <plaintext>: everything after the start tag is text, to the end of the input.
    internal void SwitchToPlaintext()
    {
        if (_position >= _source.Length) return;
        _pendingRawText = _source.Slice(_position);
        _hasPendingRawText = true;
        _position = _source.Length;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool IsEof() => _position >= _source.Length;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Advance(int count = 1) => _position += count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly char Peek() => _position < _source.Length ? _source[_position] : '\0';

    /// <summary>Reads the next token; returns a token of kind <see cref="HtmlTokenKind.Eof"/> at the end.</summary>
    public HtmlToken NextToken()
    {
        if (_hasPendingRawText)
        {
            _hasPendingRawText = false;
            var rawText = _pendingRawText;
            _pendingRawText = default;
            return new HtmlToken(HtmlTokenKind.RawText, rawText);
        }

        if (IsEof()) return new HtmlToken(HtmlTokenKind.Eof, default);

        int start = _position;
        char current = _source[_position];

        if (current == '<' && IsMarkupStart(_position + 1))
        {
            Advance();

            char next = _source[_position];
            if (next == '!')
            {
                Advance();
                if (_position + 1 < _source.Length && _source[_position] == '-' && _source[_position + 1] == '-')
                {
                    return ConsumeComment(start);
                }

                // <![CDATA[ is only a real section in foreign content; in HTML it is a bogus comment.
                if (AllowCData && _source.Slice(_position).StartsWith("[CDATA[".AsSpan(), StringComparison.Ordinal))
                {
                    int innerStart = _position + 7;
                    int end = _source.Slice(innerStart).IndexOf("]]>".AsSpan(), StringComparison.Ordinal);
                    int innerLength = end < 0 ? _source.Length - innerStart : end;
                    _position = end < 0 ? _source.Length : innerStart + end + 3;
                    return new HtmlToken(HtmlTokenKind.Text, _source.Slice(innerStart, innerLength));
                }

                // If it starts with !DOCTYPE (case-insensitive), it's a doctype
                if (_source.Slice(_position).StartsWith("DOCTYPE".AsSpan(), StringComparison.OrdinalIgnoreCase))
                {
                    return ConsumeDoctype(start);
                }

                return ConsumeBogusComment(start);
            }

            if (next == '?')
            {
                Advance();
                return ConsumeBogusComment(start);
            }

            if (next == '/')
            {
                Advance();
                // "</" at the very end is plain text; "</" followed by a non-letter is a bogus comment.
                if (IsEof()) return new HtmlToken(HtmlTokenKind.Text, _source.Slice(start, _position - start));
                if (!char.IsAsciiLetter(_source[_position])) return ConsumeBogusComment(start);
                return ConsumeTag(start, HtmlTokenKind.TagEnd);
            }

            return ConsumeTag(start, HtmlTokenKind.TagStart);
        }

        // Text runs until the next real tag/comment/doctype. A '<' that cannot start markup
        // (e.g. "a < b") and '&' (entities are decoded later) are part of the text.
        if (current == '<') Advance();
        ScanText();
        return new HtmlToken(HtmlTokenKind.Text, _source.Slice(start, _position - start));
    }

    // True if the character at `pos` (the one after a '<') begins a tag, end tag, comment,
    // doctype or processing-instruction-like construct.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly bool IsMarkupStart(int pos) =>
        pos < _source.Length && (char.IsAsciiLetter(_source[pos]) || _source[pos] is '/' or '!' or '?');

    private void ScanText()
    {
        while (true)
        {
            int idx = _source.Slice(_position).IndexOf('<'); // vectorized by the BCL
            if (idx < 0)
            {
                _position = _source.Length;
                return;
            }

            _position += idx;
            if (IsMarkupStart(_position + 1)) return;
            _position++; // stray '<': keep it as text
        }
    }

    private HtmlToken ConsumeTag(int start, HtmlTokenKind kind)
    {
        int tagNameStart = _position;
        // The name runs until '>', '/' or whitespace.
        _position += TagNameLength(_source.Slice(_position));

        int tagNameEnd = _position;
        ReadOnlySpan<char> tagName = _source.Slice(tagNameStart, tagNameEnd - tagNameStart);

        // Just return the raw tag block for now. The parser will use GetAttributes(HtmlToken)
        // which will also be SIMD-accelerated.
        // Quotes only delimit a value that follows '=' after an attribute name; elsewhere in a
        // tag (e.g. a leading '=' or a quote inside an attribute name) they are ordinary characters.
        bool canStartValue = false;
        while (!IsEof() && _source[_position] != '>')
        {
            char c = _source[_position];
            if (HtmlUtils.IsHtmlSpace(c))
            {
                Advance();
                continue;
            }
            if (c == '/')
            {
                canStartValue = false;
                Advance();
                continue;
            }
            if (c != '=' || !canStartValue)
            {
                canStartValue = true;
                Advance();
                continue;
            }

            Advance();
            while (!IsEof() && HtmlUtils.IsHtmlSpace(_source[_position])) Advance();
            if (IsEof()) break;
            char quote = _source[_position];
            if (quote == '"' || quote == '\'')
            {
                Advance();
                int qIdx = _source.Slice(_position).IndexOf(quote);
                if (qIdx >= 0) _position += qIdx + 1;
                else _position = _source.Length;
            }
            else
            {
                while (!IsEof() && !HtmlUtils.IsHtmlSpace(_source[_position]) && _source[_position] != '>') Advance();
            }
            canStartValue = false;
        }
        // A tag still open at end of input (no closing '>') is dropped, as browsers do: it must not
        // become an element that swallows the truncated remainder as attributes.
        if (IsEof()) return new HtmlToken(HtmlTokenKind.Eof, default);
        Advance(); // Skip '>'

        var token = new HtmlToken(kind, _source.Slice(start, _position - start));

        // Check if this is a raw text element that needs special handling
        if (kind == HtmlTokenKind.TagStart && AllowRawText && IsRawTextElement(tagName))
        {
            ConsumeRawText(tagName);
        }

        return token;
    }

    // Elements whose content is never markup: script/style/title/textarea plus the RAWTEXT
    // elements iframe, noembed, noframes and xmp.
    private static bool IsRawTextElement(ReadOnlySpan<char> tagName)
    {
        return tagName.Length switch
        {
            3 => tagName.Equals("xmp", StringComparison.OrdinalIgnoreCase),
            5 => tagName.Equals("style", StringComparison.OrdinalIgnoreCase) ||
                 tagName.Equals("title", StringComparison.OrdinalIgnoreCase),
            6 => tagName.Equals("script", StringComparison.OrdinalIgnoreCase) ||
                 tagName.Equals("iframe", StringComparison.OrdinalIgnoreCase),
            7 => tagName.Equals("noembed", StringComparison.OrdinalIgnoreCase),
            8 => tagName.Equals("textarea", StringComparison.OrdinalIgnoreCase) ||
                 tagName.Equals("noframes", StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private void ConsumeRawText(ReadOnlySpan<char> tagName)
    {
        // Consume everything up to the matching "</tagname" followed by whitespace, '/' or '>'
        // (ASCII case-insensitive). No whitespace is allowed between "</" and the name.
        // Script content additionally has the "escaped" / "double escaped" states: inside
        // "<!--" a nested "<script" hides the real "</script" until the matching close.
        int textStart = _position;
        bool isScript = tagName.Equals("script", StringComparison.OrdinalIgnoreCase);
        bool escaped = false, doubleEscaped = false;

        while (true)
        {
            int idx = isScript && escaped
                ? _source.Slice(_position).IndexOfAny('<', '-')
                : _source.Slice(_position).IndexOf('<');
            if (idx < 0)
            {
                // Reached EOF without a closing tag (truncated input) - still surface the content.
                _position = _source.Length;
                break;
            }

            _position += idx;
            var rest = _source.Slice(_position);

            if (rest[0] == '-')
            {
                if (rest.StartsWith("-->".AsSpan(), StringComparison.Ordinal)) { escaped = false; doubleEscaped = false; _position += 3; }
                else _position++;
                continue;
            }

            if (rest.Length > tagName.Length + 2 &&
                rest[1] == '/' &&
                rest.Slice(2, tagName.Length).Equals(tagName, StringComparison.OrdinalIgnoreCase) &&
                (HtmlUtils.IsHtmlSpace(rest[tagName.Length + 2]) || rest[tagName.Length + 2] is '>' or '/'))
            {
                if (!doubleEscaped) break; // leave the closing tag for the next NextToken() call
                doubleEscaped = false;
                _position += tagName.Length + 2;
                continue;
            }

            if (isScript)
            {
                if (!escaped && rest.StartsWith("<!--".AsSpan(), StringComparison.Ordinal))
                {
                    escaped = true;
                    _position += 4;
                    while (_position < _source.Length && _source[_position] == '-') _position++;
                    if (_position < _source.Length && _source[_position] == '>') { escaped = false; _position++; }
                    continue;
                }
                if (escaped && !doubleEscaped && rest.Length > tagName.Length + 1 &&
                    rest.Slice(1, tagName.Length).Equals(tagName, StringComparison.OrdinalIgnoreCase) &&
                    (HtmlUtils.IsHtmlSpace(rest[tagName.Length + 1]) || rest[tagName.Length + 1] is '>' or '/'))
                {
                    doubleEscaped = true;
                    _position += tagName.Length + 1;
                    continue;
                }
            }

            _position++;
        }

        if (_position > textStart)
        {
            _pendingRawText = _source.Slice(textStart, _position - textStart);
            _hasPendingRawText = true;
        }
    }

    // A tag name runs until '>', '/' or whitespace. Names are a few characters long, so a scalar loop
    // with an ASCII fast path beats a vectorized search here.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int TagNameLength(ReadOnlySpan<char> span)
    {
        int i = 0;
        for (; i < span.Length; i++)
        {
            char c = span[i];
            if ((uint)(c - '!') < 0x7F - '!')
            {
                if (c is '>' or '/') break;
                continue;
            }
            if (HtmlUtils.IsHtmlSpace(c)) break;
        }
        return i;
    }

    private static readonly SearchValues<char> AttributeNameEnd = SearchValues.Create("= \t\r\n\f>/");
    private static readonly SearchValues<char> UnquotedValueEnd = SearchValues.Create(" \t\r\n\f>");

    /// <summary>
    /// Parses the attributes of a start-tag token into <paramref name="attributes"/> (which is
    /// cleared first). Names are lower-cased and interned; when a name repeats, the first wins.
    /// </summary>
    public void GetAttributes(HtmlToken token, AttributeCollection attributes, StringInterner interner)
    {
        ReadOnlySpan<char> span = token.Value;
        attributes.Clear();
        if (span.Length < 3) return;

        // Skip '<' and the tag name
        int i = 1 + TagNameLength(span.Slice(1));

        while (i < span.Length)
        {
            while (i < span.Length && HtmlUtils.IsHtmlSpace(span[i])) i++;
            if (i >= span.Length || span[i] == '>') break;
            if (span[i] == '/') { i++; continue; } // "/" between attributes (or before '>') is ignored

            int nameStart = i;
            int nameLen = span.Slice(i).IndexOfAny(AttributeNameEnd);
            if (nameLen < 0) nameLen = span.Length - i;
            if (nameLen == 0)
            {
                // A leading '=' belongs to the attribute name, and subsequent non-delimiter chars continue the name per WHATWG.
                int restLen = span.Slice(i + 1).IndexOfAny(AttributeNameEnd);
                nameLen = restLen < 0 ? span.Length - i : 1 + restLen;
            }
            i += nameLen;
            ReadOnlySpan<char> name = span.Slice(nameStart, nameLen);

            while (i < span.Length && HtmlUtils.IsHtmlSpace(span[i])) i++;

            ReadOnlySpan<char> value = default;
            if (i < span.Length && span[i] == '=')
            {
                i++;
                while (i < span.Length && HtmlUtils.IsHtmlSpace(span[i])) i++;

                if (i < span.Length)
                {
                    char first = span[i];
                    if (first is '"' or '\'')
                    {
                        i++;
                        int qIdx = span.Slice(i).IndexOf(first);
                        if (qIdx >= 0)
                        {
                            value = span.Slice(i, qIdx);
                            i += qIdx + 1;
                        }
                        else
                        {
                            value = span.Slice(i);
                            i = span.Length;
                        }
                    }
                    else
                    {
                        int len = span.Slice(i).IndexOfAny(UnquotedValueEnd);
                        if (len < 0) len = span.Length - i;
                        value = span.Slice(i, len);
                        i += len;
                    }
                }
            }

            string attrName = interner.InternLowercase(name);
            if (attributes.Contains(attrName)) continue; // duplicate attribute: first one wins

            if (value.IsEmpty) attributes.Add(attrName, string.Empty);
            else if (!value.Contains('&')) attributes.Add(attrName, value);
            else attributes.Add(attrName, HtmlEntityDecoder.Decode(value, inAttribute: true));
        }
    }

    private HtmlToken ConsumeComment(int start)
    {
        // _position is currently at the first '-' of "<!--"
        // "<!-->" and "<!--->" are abrupt-closing empty comments; "--!>" only closes after the opening "<!--".
        int contentStart = _position + 2;
        int scan = _position;
        while (true)
        {
            int dash = _source.Slice(scan).IndexOf("--".AsSpan(), StringComparison.Ordinal);
            if (dash < 0) { _position = _source.Length; break; }
            int dashStart = scan + dash;
            int at = dashStart + 2;
            if (at < _source.Length && _source[at] == '>') { _position = at + 1; break; }
            if (dashStart >= contentStart && at + 1 < _source.Length && _source[at] == '!' && _source[at + 1] == '>') { _position = at + 2; break; }
            scan = dashStart + 1;
        }
        return new HtmlToken(HtmlTokenKind.Comment, _source.Slice(start, _position - start));
    }

    private HtmlToken ConsumeDoctype(int start)
    {
        int idx = _source.Slice(_position).IndexOf('>');
        if (idx >= 0) _position += idx + 1;
        else _position = _source.Length;
        return new HtmlToken(HtmlTokenKind.Doctype, _source.Slice(start, _position - start));
    }

    private HtmlToken ConsumeBogusComment(int start)
    {
        int idx = _source.Slice(_position).IndexOf('>');
        if (idx >= 0) _position += idx + 1;
        else _position = _source.Length;
        return new HtmlToken(HtmlTokenKind.Comment, _source.Slice(start, _position - start));
    }
}