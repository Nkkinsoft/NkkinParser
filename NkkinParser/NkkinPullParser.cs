namespace NkkinParser;

/// <summary>
/// A pull-style reader over HTML that yields tokens without building a DOM. It does not run tree
/// construction: there are no implied elements, and end tags are reported exactly as written.
/// </summary>
public ref struct NkkinPullParser
{
    private HtmlTokenizer _tokenizer;
    private HtmlToken _token;
    private AttributeCollection? _attributes;
    private StringInterner? _interner;
    private bool _attributesRead;
    private bool _lastWasRcdata;
    private bool _isRcdataText;

    /// <summary>The type of the current node: <see cref="NodeType.Element"/>, <see cref="NodeType.EndElement"/>, <see cref="NodeType.Text"/>, <see cref="NodeType.Comment"/> or <see cref="NodeType.Doctype"/>.</summary>
    public NodeType CurrentType { get; private set; }

    /// <summary>
    /// The tag name (as written; compare case-insensitively) for start and end tags, the doctype name
    /// for a doctype, and empty for text and comments.
    /// </summary>
    public ReadOnlySpan<char> CurrentName { get; private set; }

    /// <summary>The source text of the current token: the whole tag for tags, the raw (not entity-decoded) text for text.</summary>
    public ReadOnlySpan<char> CurrentValue { get; private set; }

    /// <summary>True when the current text is the verbatim content of a raw-text element such as <c>script</c> or <c>style</c>.</summary>
    public bool IsRawText { get; private set; }

    /// <summary>True when the current start tag carries the self-closing flag (<c>&lt;br/&gt;</c>; not <c>&lt;a href=x/&gt;</c>, whose value is <c>x/</c>).</summary>
    public bool IsSelfClosing { get; private set; }

    /// <summary>Creates a reader over <paramref name="input"/>.</summary>
    public NkkinPullParser(ReadOnlySpan<char> input)
    {
        _tokenizer = new HtmlTokenizer(input);
        _token = default;
        _attributes = null;
        _interner = null;
        _attributesRead = false;
        _lastWasRcdata = false;
        _isRcdataText = false;
        CurrentType = NodeType.None;
        CurrentName = default;
        CurrentValue = default;
        IsRawText = false;
        IsSelfClosing = false;
    }

    /// <summary>Advances to the next node; returns false at the end of input.</summary>
    public bool Read()
    {
        _token = _tokenizer.NextToken();
        _attributesRead = false;
        IsRawText = false;
        _isRcdataText = false;
        IsSelfClosing = false;
        CurrentName = default;

        if (_token.Kind == HtmlTokenKind.Eof)
        {
            _lastWasRcdata = false;
            CurrentType = NodeType.None;
            CurrentValue = default;
            return false;
        }

        CurrentValue = _token.Value;
        switch (_token.Kind)
        {
            case HtmlTokenKind.Text:
                _lastWasRcdata = false;
                CurrentType = NodeType.Text;
                break;
            case HtmlTokenKind.RawText:
                CurrentType = NodeType.Text;
                IsRawText = true;
                _isRcdataText = _lastWasRcdata;
                _lastWasRcdata = false;
                break;
            case HtmlTokenKind.TagStart:
                CurrentType = NodeType.Element;
                CurrentName = HtmlUtils.ExtractTagName(_token.Value);
                IsSelfClosing = HtmlUtils.IsSelfClosingStartTag(_token.Value);
                _lastWasRcdata = CurrentName.Equals("title", StringComparison.OrdinalIgnoreCase) ||
                                 CurrentName.Equals("textarea", StringComparison.OrdinalIgnoreCase);
                break;
            case HtmlTokenKind.TagEnd:
                _lastWasRcdata = false;
                CurrentType = NodeType.EndElement;
                CurrentName = HtmlUtils.ExtractTagName(_token.Value);
                break;
            case HtmlTokenKind.Comment:
                _lastWasRcdata = false;
                CurrentType = NodeType.Comment;
                break;
            case HtmlTokenKind.Doctype:
                _lastWasRcdata = false;
                CurrentType = NodeType.Doctype;
                CurrentName = ExtractDoctypeName(_token.Value);
                break;
            default:
                _lastWasRcdata = false;
                CurrentType = NodeType.None;
                break;
        }
        return true;
    }

    /// <summary>
    /// The text of the current text node with character references decoded (raw-text content such as
    /// script/style source is returned unchanged; RCDATA elements <c>title</c> and <c>textarea</c> are decoded). Empty for other node types.
    /// </summary>
    public readonly string GetDecodedText()
    {
        if (CurrentType != NodeType.Text) return string.Empty;
        if ((IsRawText && !_isRcdataText) || CurrentValue.IndexOf('&') < 0) return CurrentValue.ToString();
        return HtmlEntityDecoder.Decode(CurrentValue);
    }

    /// <summary>
    /// The attributes of the current start tag (names lower-cased, values decoded, first duplicate
    /// wins). The returned collection is reused by the next call, so copy what you need to keep.
    /// Empty for anything that is not a start tag.
    /// </summary>
    public AttributeCollection GetAttributes()
    {
        _attributes ??= new AttributeCollection();
        if (_attributesRead) return _attributes;
        _attributesRead = true;

        _attributes.Clear();
        if (CurrentType == NodeType.Element)
        {
            _interner ??= new StringInterner(null!);
            _tokenizer.GetAttributes(_token, _attributes, _interner);
        }
        return _attributes;
    }

    /// <summary>Gets the value of attribute <paramref name="name"/> on the current start tag.</summary>
    public bool TryGetAttribute(string name, out string value)
    {
        var attributes = GetAttributes();
        if (attributes.Contains(name))
        {
            value = attributes.Get(name);
            return true;
        }
        value = string.Empty;
        return false;
    }

    // "<!DOCTYPE html ...>" -> "html"
    private static ReadOnlySpan<char> ExtractDoctypeName(ReadOnlySpan<char> raw)
    {
        int i = raw.StartsWith("<!", StringComparison.Ordinal) ? 2 : 0;
        if (raw.Length - i >= 7 && raw.Slice(i, 7).Equals("doctype", StringComparison.OrdinalIgnoreCase)) i += 7;
        while (i < raw.Length && HtmlUtils.IsHtmlSpace(raw[i])) i++;
        int start = i;
        while (i < raw.Length && !HtmlUtils.IsHtmlSpace(raw[i]) && raw[i] != '>') i++;
        return raw.Slice(start, i - start);
    }
}
