namespace NkkinParser;

/// <summary>The kind of a token produced by <see cref="HtmlTokenizer"/>.</summary>
public enum HtmlTokenKind : byte
{
    /// <summary>End of input.</summary>
    Eof,
    /// <summary>A run of character data (entities not yet decoded).</summary>
    Text,
    /// <summary>A start tag, including attributes.</summary>
    TagStart,
    /// <summary>An end tag.</summary>
    TagEnd,
    /// <summary>A comment or bogus comment.</summary>
    Comment,
    /// <summary>A DOCTYPE declaration.</summary>
    Doctype,
    // The content of a raw-text element (<script>/<style>/<title>/<textarea>), emitted as its
    // own token right after that element's TagStart token. Kept distinct from Text because
    // <script>/<style> content must never be entity-decoded or whitespace-normalized like
    // ordinary text.
    /// <summary>The verbatim content of a raw-text element such as script, style, title or textarea.</summary>
    RawText
}

/// <summary>A single lexical token: its kind plus a span over the source text.</summary>
public readonly ref struct HtmlToken(HtmlTokenKind kind, ReadOnlySpan<char> value)
{
    /// <summary>The token kind.</summary>
    public HtmlTokenKind Kind { get; } = kind;
    /// <summary>The source text of the token.</summary>
    public ReadOnlySpan<char> Value { get; } = value;
}