using NkkinParser.Markdown;

namespace NkkinParser;

/// <summary>HTML to Markdown conversion.</summary>
public static class MarkdownExtensions
{
    /// <summary>
    /// Converts <paramref name="node"/> to Markdown (CommonMark, with GitHub's pipe tables, <c>~~strikethrough~~</c>
    /// and <c>[x]</c> task lists). Headings, paragraphs, block quotes, nested lists, fenced code blocks (with the
    /// language from a <c>language-*</c> or <c>lang-*</c> class), inline code, emphasis, links and images are kept;
    /// text that would read as Markdown syntax is backslash-escaped. Content nobody reads (<c>script</c>,
    /// <c>style</c>, <c>template</c>, the <c>head</c>, form controls, media) is left out, and other elements keep
    /// only their text. For a <see cref="Document"/>, only the body is converted; for an element, the element
    /// itself is included (an <c>h1</c> gives <c># Title</c>). The walk is iterative, so very deep trees are fine.
    /// </summary>
    /// <param name="node">The document, element or text to convert.</param>
    /// <param name="options">Conversion options; <see langword="null"/> for the defaults.</param>
    /// <returns>The Markdown text, without a trailing newline.</returns>
    /// <example>
    /// <code>
    /// using var parser = new HtmlParser("&lt;h1&gt;Hi&lt;/h1&gt;&lt;p&gt;A &lt;a href='/x'&gt;link&lt;/a&gt;&lt;/p&gt;");
    /// string md = parser.Parse().ToMarkdown(); // "# Hi\n\nA [link](/x)"
    /// </code>
    /// </example>
    public static string ToMarkdown(this Node node, MarkdownOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(node);
        return MarkdownConverter.Convert(node, options ?? MarkdownOptions.Default);
    }
}
