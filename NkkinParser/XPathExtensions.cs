using System.Collections.Immutable;
using NkkinParser.XPath;

namespace NkkinParser;

/// <summary>
/// XPath 1.0 queries on any node, with the method names HtmlAgilityPack uses. Expressions are compiled
/// once and cached process-wide; use <see cref="XPathExpression.Compile"/> to hold one yourself or to
/// pass variables.
/// </summary>
public static class XPathExtensions
{
    /// <summary>
    /// The nodes <paramref name="xpath"/> selects from <paramref name="node"/>, in document order (an
    /// empty array when nothing matches). An attribute result is reported as its element.
    /// </summary>
    /// <exception cref="XPathException">The expression is invalid or does not return a node-set.</exception>
    public static ImmutableArray<Node> SelectNodes(this Node node, string xpath) =>
        XPathExpression.GetCached(xpath).SelectNodes(node);

    /// <summary>The first node <paramref name="xpath"/> selects in document order, or <see langword="null"/>.</summary>
    /// <exception cref="XPathException">The expression is invalid or does not return a node-set.</exception>
    public static Node? SelectSingleNode(this Node node, string xpath) =>
        XPathExpression.GetCached(xpath).SelectSingleNode(node);

    /// <summary>The elements <paramref name="xpath"/> selects, in document order (other node kinds are left out).</summary>
    /// <exception cref="XPathException">The expression is invalid or does not return a node-set.</exception>
    public static ImmutableArray<Element> SelectElements(this Node node, string xpath) =>
        XPathExpression.GetCached(xpath).SelectElements(node);

    /// <summary>
    /// The string-values of what <paramref name="xpath"/> selects: <c>//a/@href</c> gives the link targets,
    /// <c>//h2/text()</c> the heading text. A string, number or boolean result gives one value.
    /// </summary>
    /// <exception cref="XPathException">The expression is invalid.</exception>
    public static ImmutableArray<string> SelectValues(this Node node, string xpath) =>
        XPathExpression.GetCached(xpath).SelectValues(node);

    /// <summary>Evaluates any XPath expression (<c>count(//a)</c>, <c>string(//title)</c>, <c>//a/@href</c>).</summary>
    /// <exception cref="XPathException">The expression is invalid.</exception>
    public static XPathValue EvaluateXPath(this Node node, string xpath) =>
        XPathExpression.GetCached(xpath).Evaluate(node);
}
