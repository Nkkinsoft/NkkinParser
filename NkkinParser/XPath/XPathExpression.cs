using System.Collections.Concurrent;
using System.Collections.Immutable;

namespace NkkinParser.XPath;

/// <summary>
/// A compiled XPath 1.0 expression. It holds no reference to a document, so one instance can be
/// cached and evaluated against any number of documents and threads.
/// </summary>
/// <remarks>
/// The whole XPath 1.0 language is supported: the 13 axes (the namespace axis is always empty),
/// node tests, predicates, unions, variables and the core function library. Element and attribute
/// names match case-insensitively, as HTML names do (<c>//DIV</c> finds <c>&lt;div&gt;</c>), and
/// SVG/MathML elements can be selected with the <c>svg:</c> and <c>math:</c> prefixes. Four extension
/// functions help with HTML: <c>ends-with(s, t)</c>, <c>lower-case(s)</c>, <c>upper-case(s)</c> and
/// <c>has-class(name)</c>. Template content is inert, as for CSS queries: <c>//div</c> does not reach
/// into a <c>&lt;template&gt;</c>, but a path that starts at the template does.
/// </remarks>
public sealed class XPathExpression
{
    private static readonly ConcurrentDictionary<string, XPathExpression> Cache = new(StringComparer.Ordinal);
    private const int CacheLimit = 512;

    private readonly XExpr _root;

    private XPathExpression(string expression, XExpr root)
    {
        Expression = expression;
        _root = root;
    }

    /// <summary>The expression text.</summary>
    public string Expression { get; }

    /// <summary>The result type when it is known before evaluation (<see langword="null"/> when it depends on a variable).</summary>
    public XPathValueKind? ResultKind => _root.StaticKind;

    /// <summary>Parses <paramref name="expression"/>. Throws <see cref="XPathException"/> when it is not valid XPath 1.0.</summary>
    public static XPathExpression Compile(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return new XPathExpression(expression, XPathParser.Parse(expression));
    }

    // Process-wide cache used by the extension methods, keyed on the expression text.
    internal static XPathExpression GetCached(string expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (Cache.TryGetValue(expression, out var hit)) return hit;
        var compiled = Compile(expression);
        if (Cache.Count >= CacheLimit) Cache.Clear();
        Cache[expression] = compiled;
        return compiled;
    }

    /// <summary>
    /// Evaluates the expression with <paramref name="context"/> as the context node.
    /// </summary>
    /// <param name="context">The context node: a document, an element, or any other node.</param>
    /// <param name="variables">
    /// Values for <c>$name</c> references: strings, numbers, booleans, a <see cref="Node"/>, a sequence of
    /// nodes or <see cref="XPathItem"/>s, or an <see cref="XPathValue"/>.
    /// </param>
    public XPathValue Evaluate(Node context, IReadOnlyDictionary<string, object?>? variables = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        return Run(context, variables).ToPublic();
    }

    /// <summary>
    /// The nodes the expression selects, in document order. An attribute in the result is reported as
    /// the element that carries it (as HtmlAgilityPack does), once.
    /// Throws <see cref="XPathException"/> when the expression does not return a node-set.
    /// </summary>
    public ImmutableArray<Node> SelectNodes(Node context, IReadOnlyDictionary<string, object?>? variables = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var nodes = Run(context, variables).AsNodeSet("SelectNodes");
        var builder = ImmutableArray.CreateBuilder<Node>(nodes.Count);
        Node? previous = null;
        foreach (var node in nodes)
        {
            // Attributes sort right after their element, so repeats are always adjacent.
            if (ReferenceEquals(node.Node, previous)) continue;
            builder.Add(node.Node);
            previous = node.Node;
        }
        return builder.DrainToImmutable();
    }

    /// <summary>The first selected node in document order, or <see langword="null"/>.</summary>
    public Node? SelectSingleNode(Node context, IReadOnlyDictionary<string, object?>? variables = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var nodes = Run(context, variables).AsNodeSet("SelectSingleNode");
        return nodes.Count > 0 ? nodes[0].Node : null;
    }

    /// <summary>The selected elements in document order (text, comment and attribute results are left out).</summary>
    public ImmutableArray<Element> SelectElements(Node context, IReadOnlyDictionary<string, object?>? variables = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var nodes = Run(context, variables).AsNodeSet("SelectElements");
        var builder = ImmutableArray.CreateBuilder<Element>(nodes.Count);
        foreach (var node in nodes)
            if (!node.IsAttribute && node.Node is Element element) builder.Add(element);
        return builder.DrainToImmutable();
    }

    /// <summary>
    /// The string-values of the selected nodes (attribute values, text, element text), or a single
    /// string when the expression returns a string, number or boolean.
    /// </summary>
    public ImmutableArray<string> SelectValues(Node context, IReadOnlyDictionary<string, object?>? variables = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        var value = Run(context, variables);
        if (value.Kind != XPathValueKind.NodeSet) return [value.AsString()];
        var builder = ImmutableArray.CreateBuilder<string>(value.Nodes!.Count);
        foreach (var node in value.Nodes) builder.Add(XPathNodes.StringValue(node));
        return builder.MoveToImmutable();
    }

    private XValue Run(Node context, IReadOnlyDictionary<string, object?>? variables)
    {
        var evaluation = new XPathEvaluation(variables);
        return _root.Eval(new XContext(new XNode(context), 1, 1, evaluation));
    }

    /// <inheritdoc />
    public override string ToString() => Expression;
}
