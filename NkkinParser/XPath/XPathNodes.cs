using System.Text;

namespace NkkinParser.XPath;

// A node of the XPath data model: a DOM node, or attribute AttributeIndex of an element.
internal readonly struct XNode(Node node, int attributeIndex = -1) : IEquatable<XNode>
{
    public readonly Node Node = node;
    public readonly int Attr = attributeIndex;

    public bool IsAttribute => Attr >= 0;

    public bool Equals(XNode other) => ReferenceEquals(Node, other.Node) && Attr == other.Attr;
    public override bool Equals(object? obj) => obj is XNode other && Equals(other);
    public override int GetHashCode() => HashCode.Combine(Node, Attr);

    public XPathItem ToItem() => new(Node, Attr);
}

internal enum XAxis : byte
{
    Child, Descendant, DescendantOrSelf, Parent, Ancestor, AncestorOrSelf,
    FollowingSibling, PrecedingSibling, Following, Preceding, Attribute, Self, Namespace
}

internal enum XTestKind : byte { Name, AnyName, PrefixAny, Node, Text, Comment, ProcessingInstruction }

internal sealed class XNodeTest(XTestKind kind, string localName = "", string prefix = "")
{
    public readonly XTestKind Kind = kind;
    public readonly string LocalName = localName;
    public readonly string Prefix = prefix;
    public readonly ElementNamespace? Namespace = ResolvePrefix(prefix);

    public static readonly XNodeTest AnyNode = new(XTestKind.Node);

    private static ElementNamespace? ResolvePrefix(string prefix) => prefix.ToLowerInvariant() switch
    {
        "" => null,
        "html" or "xhtml" or "h" => ElementNamespace.Html,
        "svg" => ElementNamespace.Svg,
        "math" or "mathml" or "m" => ElementNamespace.MathMl,
        _ => throw new XPathException($"Unknown namespace prefix '{prefix}'. Known prefixes: html, svg, math."),
    };

    // The principal node type is attribute on the attribute axis and element everywhere else.
    public bool Matches(Node node, bool attributeAxis)
    {
        switch (Kind)
        {
            case XTestKind.Node:
                return node.NodeType != NodeType.Doctype;
            case XTestKind.Text:
                return node.NodeType == NodeType.Text;
            case XTestKind.Comment:
                return node.NodeType == NodeType.Comment;
            case XTestKind.ProcessingInstruction:
                return false;
        }
        if (attributeAxis || node is not Element element) return false;
        if (Namespace is { } ns && element.Namespace != ns) return false;
        return Kind != XTestKind.Name || string.Equals(element.TagName, LocalName, StringComparison.OrdinalIgnoreCase);
    }

    public bool MatchesAttribute(string name) => Kind switch
    {
        XTestKind.Node or XTestKind.AnyName => true,
        XTestKind.Name => Prefix.Length == 0 && string.Equals(name, LocalName, StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    public override string ToString() => Kind switch
    {
        XTestKind.Name => Prefix.Length > 0 ? Prefix + ":" + LocalName : LocalName,
        XTestKind.AnyName => "*",
        XTestKind.PrefixAny => Prefix + ":*",
        XTestKind.Node => "node()",
        XTestKind.Text => "text()",
        XTestKind.Comment => "comment()",
        _ => "processing-instruction()",
    };
}

internal static class XPathNodes
{
    public static bool IsReverse(XAxis axis) =>
        axis is XAxis.Ancestor or XAxis.AncestorOrSelf or XAxis.Preceding or XAxis.PrecedingSibling or XAxis.Parent;

    private static bool Visible(Node node) => node.NodeType != NodeType.Doctype;

    /// <summary>Adds the nodes on <paramref name="axis"/> from <paramref name="context"/> that pass <paramref name="test"/>, in axis order.</summary>
    public static void Collect(XNode context, XAxis axis, XNodeTest test, List<XNode> output)
    {
        var node = context.Node;
        if (context.IsAttribute)
        {
            switch (axis)
            {
                case XAxis.Self:
                    if (test.Kind is XTestKind.Node) output.Add(context);
                    return;
                case XAxis.Parent:
                    if (test.Matches(node, false)) output.Add(new XNode(node));
                    return;
                case XAxis.AncestorOrSelf:
                    if (test.Kind is XTestKind.Node) output.Add(context);
                    goto case XAxis.Ancestor;
                case XAxis.Ancestor:
                    for (Node? n = node; n != null; n = n.Parent)
                        if (test.Matches(n, false)) output.Add(new XNode(n));
                    return;
                case XAxis.Following:
                    // Everything after the owner element's start in document order (its content included).
                    CollectDescendants(node, test, output, includeSelf: false);
                    CollectFollowing(node, test, output);
                    return;
                case XAxis.Preceding:
                    CollectPreceding(node, test, output);
                    return;
                default:
                    return; // attributes have no children or siblings
            }
        }

        switch (axis)
        {
            case XAxis.Child:
                for (var c = node.FirstChild; c != null; c = c.NextSibling)
                    if (test.Matches(c, false)) output.Add(new XNode(c));
                break;
            case XAxis.Descendant:
                CollectDescendants(node, test, output, includeSelf: false);
                break;
            case XAxis.DescendantOrSelf:
                CollectDescendants(node, test, output, includeSelf: true);
                break;
            case XAxis.Self:
                if (test.Matches(node, false)) output.Add(context);
                break;
            case XAxis.Parent:
                if (node.Parent is { } parent && test.Matches(parent, false)) output.Add(new XNode(parent));
                break;
            case XAxis.Ancestor:
                for (var n = node.Parent; n != null; n = n.Parent)
                    if (test.Matches(n, false)) output.Add(new XNode(n));
                break;
            case XAxis.AncestorOrSelf:
                for (Node? n = node; n != null; n = n.Parent)
                    if (test.Matches(n, false)) output.Add(new XNode(n));
                break;
            case XAxis.FollowingSibling:
                if (node.Parent is null) break;
                for (var s = node.NextSibling; s != null; s = s.NextSibling)
                    if (test.Matches(s, false)) output.Add(new XNode(s));
                break;
            case XAxis.PrecedingSibling:
                if (node.Parent is null) break;
                for (var s = node.PreviousSibling; s != null; s = s.PreviousSibling)
                    if (test.Matches(s, false)) output.Add(new XNode(s));
                break;
            case XAxis.Following:
                CollectFollowing(node, test, output);
                break;
            case XAxis.Preceding:
                CollectPreceding(node, test, output);
                break;
            case XAxis.Attribute:
                if (node is Element element)
                {
                    var attributes = element.Attributes;
                    for (int i = 0; i < attributes.Count; i++)
                        if (test.MatchesAttribute(attributes.GetNameAt(i))) output.Add(new XNode(element, i));
                }
                break;
            case XAxis.Namespace:
                break;
        }
    }

    // Pre-order walk of the subtree under root. Template content is inert (as for CSS queries):
    // it is entered only when the walk starts at the template itself.
    public static void CollectDescendants(Node root, XNodeTest test, List<XNode> output, bool includeSelf)
    {
        if (includeSelf && test.Matches(root, false)) output.Add(new XNode(root));
        var node = root.FirstChild;
        while (node != null)
        {
            if (Visible(node) && test.Matches(node, false)) output.Add(new XNode(node));

            Node? next = node is Element { IsTemplate: true } ? null : node.FirstChild;
            if (next is null)
            {
                while (node.NextSibling is null)
                {
                    node = node.Parent;
                    if (node is null || ReferenceEquals(node, root)) return;
                }
                next = node.NextSibling;
            }
            node = next;
        }
    }

    // Nodes after node in document order that are not its descendants.
    private static void CollectFollowing(Node node, XNodeTest test, List<XNode> output)
    {
        for (Node? n = node; n != null; n = n.Parent)
        {
            for (var s = n.NextSibling; s != null; s = s.NextSibling)
                CollectDescendants(s, test, output, includeSelf: true);
        }
    }

    // Nodes before node in document order that are not its ancestors, in reverse document order.
    private static void CollectPreceding(Node node, XNodeTest test, List<XNode> output)
    {
        var subtree = new List<XNode>();
        for (Node? n = node; n != null; n = n.Parent)
        {
            for (var s = n.PreviousSibling; s != null; s = s.PreviousSibling)
            {
                subtree.Clear();
                CollectDescendants(s, test, subtree, includeSelf: true);
                for (int i = subtree.Count - 1; i >= 0; i--) output.Add(subtree[i]);
            }
        }
    }

    public static Node Root(Node node)
    {
        while (node.Parent is { } parent) node = parent;
        return node;
    }

    public static string StringValue(XNode node)
    {
        if (node.IsAttribute) return ((Element)node.Node).Attributes.GetAt(node.Attr).Value;
        return node.Node switch
        {
            Text text => text.Data,
            Comment comment => comment.Data,
            Element element => element.TextContent,
            Document document => DescendantText(document),
            _ => string.Empty,
        };
    }

    private static string DescendantText(Node root)
    {
        var sb = new StringBuilder();
        var node = root.FirstChild;
        while (node != null)
        {
            if (node is Text text) sb.Append(text.Data);
            Node? next = node is Element { IsTemplate: true } ? null : node.FirstChild;
            if (next is null)
            {
                while (node.NextSibling is null)
                {
                    node = node.Parent;
                    if (node is null || ReferenceEquals(node, root)) return sb.ToString();
                }
                next = node.NextSibling;
            }
            node = next;
        }
        return sb.ToString();
    }

    public static string LocalName(XNode node)
    {
        if (node.IsAttribute)
        {
            string name = ((Element)node.Node).Attributes.GetNameAt(node.Attr);
            int colon = name.IndexOf(':');
            return colon >= 0 ? name[(colon + 1)..] : name;
        }
        return node.Node is Element element ? element.TagName : string.Empty;
    }

    public static string QualifiedName(XNode node) =>
        node.IsAttribute ? ((Element)node.Node).Attributes.GetNameAt(node.Attr)
        : node.Node is Element element ? element.TagName : string.Empty;

    public static string NamespaceUri(XNode node)
    {
        if (node.IsAttribute || node.Node is not Element element) return string.Empty;
        return element.Namespace switch
        {
            ElementNamespace.Svg => "http://www.w3.org/2000/svg",
            ElementNamespace.MathMl => "http://www.w3.org/1998/Math/MathML",
            _ => "http://www.w3.org/1999/xhtml",
        };
    }

    // Document order. Small sets compare ancestor paths; larger ones number the whole tree once.
    public static void SortAndDedupe(List<XNode> nodes, XPathEvaluation evaluation)
    {
        if (nodes.Count < 2) return;
        if (IsSortedUnique(nodes, evaluation)) return;
        if (nodes.Count <= 32)
            nodes.Sort(CompareByPath);
        else
        {
            var order = evaluation.GetOrder(Root(nodes[0].Node));
            nodes.Sort((a, b) => CompareByOrder(a, b, order));
        }

        int write = 1;
        for (int read = 1; read < nodes.Count; read++)
            if (!nodes[read].Equals(nodes[write - 1])) nodes[write++] = nodes[read];
        nodes.RemoveRange(write, nodes.Count - write);
    }

    private static bool IsSortedUnique(List<XNode> nodes, XPathEvaluation evaluation)
    {
        if (nodes.Count > 32)
        {
            var order = evaluation.GetOrder(Root(nodes[0].Node));
            for (int i = 1; i < nodes.Count; i++)
                if (CompareByOrder(nodes[i - 1], nodes[i], order) >= 0) return false;
            return true;
        }
        for (int i = 1; i < nodes.Count; i++)
            if (CompareByPath(nodes[i - 1], nodes[i]) >= 0) return false;
        return true;
    }

    private static int CompareByOrder(XNode a, XNode b, Dictionary<Node, int> order)
    {
        if (ReferenceEquals(a.Node, b.Node)) return a.Attr.CompareTo(b.Attr);
        int x = order.TryGetValue(a.Node, out var ia) ? ia : int.MaxValue;
        int y = order.TryGetValue(b.Node, out var ib) ? ib : int.MaxValue;
        if (x != y) return x.CompareTo(y);
        return CompareByPath(a, b);
    }

    public static int CompareByPath(XNode a, XNode b)
    {
        if (ReferenceEquals(a.Node, b.Node)) return a.Attr.CompareTo(b.Attr);
        Node x = a.Node, y = b.Node;
        int dx = Depth(x), dy = Depth(y);
        // An ancestor comes before its descendants (and an element before its attributes' descendants).
        while (dx > dy) { x = x.Parent!; dx--; }
        while (dy > dx) { y = y.Parent!; dy--; }
        if (ReferenceEquals(x, y)) return a.Node == x ? -1 : 1;
        while (!ReferenceEquals(x.Parent, y.Parent))
        {
            x = x.Parent!;
            y = y.Parent!;
            if (x is null || y is null) return 0;
        }
        if (x.Parent is null) // different trees: any stable order
            return RuntimeHelpersHash(x).CompareTo(RuntimeHelpersHash(y));
        for (var s = x.NextSibling; s != null; s = s.NextSibling)
            if (ReferenceEquals(s, y)) return -1;
        return 1;
    }

    private static int RuntimeHelpersHash(Node node) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(node);

    private static int Depth(Node node)
    {
        int depth = 0;
        for (var n = node.Parent; n != null; n = n.Parent) depth++;
        return depth;
    }

    public static Dictionary<Node, int> NumberTree(Node root)
    {
        var order = new Dictionary<Node, int>(ReferenceEqualityComparer.Instance);
        int index = 0;
        Node? node = root;
        while (node != null)
        {
            order[node] = index++;
            Node? next = node.FirstChild;
            if (next is null)
            {
                while (node != null && !ReferenceEquals(node, root) && node.NextSibling is null) node = node.Parent;
                if (node is null || ReferenceEquals(node, root)) break;
                next = node.NextSibling;
            }
            node = next;
        }
        return order;
    }

    /// <summary>True if <paramref name="node"/> is inside the subtree of <paramref name="ancestor"/> (not equal to it).</summary>
    public static bool IsDescendantOf(Node node, Node ancestor)
    {
        for (var n = node.Parent; n != null; n = n.Parent)
            if (ReferenceEquals(n, ancestor)) return true;
        return false;
    }
}
