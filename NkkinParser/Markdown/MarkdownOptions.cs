namespace NkkinParser.Markdown;

/// <summary>How <c>br</c> line breaks are written in Markdown.</summary>
public enum MarkdownLineBreak
{
    /// <summary>A backslash at the end of the line (<c>a\</c>). Survives editors that trim trailing spaces.</summary>
    Backslash,

    /// <summary>Two spaces at the end of the line (<c>a  </c>), the original Markdown syntax.</summary>
    TwoSpaces,
}

/// <summary>Options for <see cref="MarkdownExtensions.ToMarkdown(Node, MarkdownOptions?)"/>.</summary>
public sealed class MarkdownOptions
{
    /// <summary>Shared default options. Read-only in practice: create a new instance to change anything.</summary>
    internal static readonly MarkdownOptions Default = new();

    /// <summary>The bullet for unordered list items: <c>'-'</c> (default), <c>'*'</c> or <c>'+'</c>.</summary>
    public char BulletMarker { get; init; } = '-';

    /// <summary>How <c>br</c> is written. Defaults to <see cref="MarkdownLineBreak.Backslash"/>.</summary>
    public MarkdownLineBreak LineBreak { get; init; } = MarkdownLineBreak.Backslash;

    /// <summary>
    /// Makes link and image addresses absolute against the document's <c>&lt;base href&gt;</c> or
    /// <see cref="Document.BaseUri"/> when it has one. Defaults to <see langword="true"/>; addresses stay
    /// as written when the document has no base.
    /// </summary>
    public bool ResolveUrls { get; init; } = true;

    /// <summary>
    /// Keeps images whose address is a <c>data:</c> URI. Defaults to <see langword="false"/>: such images
    /// are written as their alt text, since an inline image can be megabytes long.
    /// </summary>
    public bool KeepDataUriImages { get; init; }

    internal string Bullet => BulletMarker is '-' or '*' or '+'
        ? BulletMarker + " "
        : throw new ArgumentException("BulletMarker must be '-', '*' or '+'.", nameof(BulletMarker));
}
