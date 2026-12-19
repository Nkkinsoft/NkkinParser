namespace NkkinParser;

/// <summary>
/// How <see cref="HtmlSerializer"/> writes HTML. The defaults give the same output as
/// <see cref="Node.OuterHtml"/>; <see cref="Pretty"/> and <see cref="Minified"/> are ready-made presets.
/// </summary>
public sealed class HtmlSerializerOptions
{
    /// <summary>The default output: compact, every comment kept, every attribute value quoted.</summary>
    public static HtmlSerializerOptions Default { get; } = new();

    /// <summary>Indented output, two spaces per level (see <see cref="Indent"/>).</summary>
    public static HtmlSerializerOptions Pretty { get; } = new() { Indent = true };

    /// <summary>
    /// Smaller output that parses to the same elements and text: comments dropped, empty attribute values
    /// written as bare names and quotes left off attribute values that do not need them.
    /// </summary>
    public static HtmlSerializerOptions Minified { get; } = new()
    {
        OmitComments = true,
        OmitEmptyAttributeValues = true,
        OmitAttributeQuotes = true,
    };

    /// <summary>
    /// Puts each child on its own indented line where whitespace there carries no meaning: inside an
    /// element whose children are all block-level elements or comments (text and inline elements such as
    /// <c>&lt;b&gt;</c>, <c>&lt;a&gt;</c> or <c>&lt;img&gt;</c> stay on one line, and <c>pre</c>,
    /// <c>textarea</c>, <c>script</c>, <c>style</c> and SVG/MathML content are written as they are).
    /// Reparsing the output gives the same tree. Whitespace-only text between block elements is dropped,
    /// and a browser may show a space between two custom elements laid out inline. Indentation stops
    /// growing after 64 levels, so very deep input does not blow up the output.
    /// </summary>
    public bool Indent { get; init; }

    /// <summary>The text written once per nesting level when <see cref="Indent"/> is on (default two spaces).</summary>
    public string IndentChars { get; init; } = "  ";

    /// <summary>The line break written when <see cref="Indent"/> is on (default <c>\n</c>).</summary>
    public string NewLine { get; init; } = "\n";

    /// <summary>Leaves comments out of the output (this also drops IE conditional comments).</summary>
    public bool OmitComments { get; init; }

    /// <summary>Writes an attribute whose value is empty as its bare name (<c>disabled</c>, not <c>disabled=""</c>).</summary>
    public bool OmitEmptyAttributeValues { get; init; }

    /// <summary>
    /// Leaves the quotes off an attribute value when HTML allows it (no whitespace, quotes, <c>=</c>,
    /// <c>&lt;</c>, <c>&gt;</c> or backtick, and not ending in <c>/</c>).
    /// </summary>
    public bool OmitAttributeQuotes { get; init; }

    internal bool IsDefault => !Indent && !OmitComments && !OmitEmptyAttributeValues && !OmitAttributeQuotes;
}
