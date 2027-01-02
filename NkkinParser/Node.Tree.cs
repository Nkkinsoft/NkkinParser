using System.Collections.Immutable;

namespace NkkinParser;

/// <summary>Where <see cref="Element.InsertAdjacentHtml"/> and its siblings put the new content.</summary>
public enum AdjacentPosition
{
    /// <summary>Before the element itself (<c>beforebegin</c>).</summary>
    BeforeBegin,
    /// <summary>Inside the element, before its first child (<c>afterbegin</c>).</summary>
    AfterBegin,
    /// <summary>Inside the element, after its last child (<c>beforeend</c>).</summary>
    BeforeEnd,
    /// <summary>After the element itself (<c>afterend</c>).</summary>
    AfterEnd,
}

// The DOM standard's ParentNode/ChildNode conveniences and lookups. Every walk is iterative, so
// input nested tens of thousands of levels deep is fine, and the edits validate like AppendChild.
public abstract partial class Node
{
    /// <summary>
    /// Appends <paramref name="nodes"/> after the last child, in order, as the DOM's <c>append()</c> does.
    /// Every node is checked before anything moves, so a bad node leaves the tree unchanged.
    /// </summary>
    public void Append(params ReadOnlySpan<Node> nodes)
    {
        ValidateInsertAll(this, nodes);
        foreach (var node in nodes) AppendChild(node);
    }

    /// <summary>Inserts <paramref name="nodes"/> before the first child, in order, as the DOM's <c>prepend()</c> does.</summary>
    public void Prepend(params ReadOnlySpan<Node> nodes)
    {
        ValidateInsertAll(this, nodes);
        foreach (var node in nodes) node.Remove();
        InsertAllBefore(this, nodes, FirstChild);
    }

    /// <summary>Replaces every child with <paramref name="nodes"/>, as the DOM's <c>replaceChildren()</c> does.</summary>
    public void ReplaceChildren(params ReadOnlySpan<Node> nodes)
    {
        ValidateInsertAll(this, nodes);
        foreach (var node in nodes) node.Remove();
        RemoveAllChildren();
        foreach (var node in nodes) AppendChild(node);
    }

    /// <summary>
    /// Inserts <paramref name="nodes"/> just before this node, in order, as the DOM's <c>before()</c> does.
    /// Does nothing when this node has no parent.
    /// </summary>
    public void Before(params ReadOnlySpan<Node> nodes)
    {
        if (Parent is not { } parent) return;
        ValidateInsertAll(parent, nodes);
        // The reference is the nearest earlier sibling that is not being moved; the nodes are taken out first.
        var previous = PreviousSibling;
        while (previous is not null && IsIn(previous, nodes)) previous = previous.PreviousSibling;
        foreach (var node in nodes) node.Remove();
        InsertAllBefore(parent, nodes, previous is null ? parent.FirstChild : previous.NextSibling);
    }

    /// <summary>
    /// Inserts <paramref name="nodes"/> just after this node, in order, as the DOM's <c>after()</c> does.
    /// Does nothing when this node has no parent.
    /// </summary>
    public void After(params ReadOnlySpan<Node> nodes)
    {
        if (Parent is not { } parent) return;
        ValidateInsertAll(parent, nodes);
        var next = NextSibling;
        while (next is not null && IsIn(next, nodes)) next = next.NextSibling;
        foreach (var node in nodes) node.Remove();
        InsertAllBefore(parent, nodes, next);
    }

    /// <summary>
    /// Puts <paramref name="nodes"/> where this node is and detaches this node, as the DOM's
    /// <c>replaceWith()</c> does. Does nothing when this node has no parent.
    /// </summary>
    public void ReplaceWith(params ReadOnlySpan<Node> nodes)
    {
        if (Parent is not { } parent) return;
        ValidateInsertAll(parent, nodes);
        var next = NextSibling;
        while (next is not null && IsIn(next, nodes)) next = next.NextSibling;
        foreach (var node in nodes) node.Remove();
        if (!IsIn(this, nodes)) Remove();
        InsertAllBefore(parent, nodes, next);
    }

    /// <summary>
    /// Puts <paramref name="wrapper"/> where this node is and moves this node into it as its last child.
    /// Returns <paramref name="wrapper"/>.
    /// </summary>
    public Element Wrap(Element wrapper)
    {
        ArgumentNullException.ThrowIfNull(wrapper);
        if (wrapper.Contains(this) || Contains(wrapper))
            throw new ArgumentException("The wrapper cannot be this node, one of its ancestors or one of its descendants.", nameof(wrapper));
        if (Parent is { } parent) parent.InsertBefore(wrapper, this);
        wrapper.AppendChild(this);
        return wrapper;
    }

    /// <summary>
    /// Merges adjacent text nodes and removes empty ones in this node's subtree, as the DOM's
    /// <c>normalize()</c> does.
    /// </summary>
    public void Normalize()
    {
        Node? node = FirstChild;
        while (node is not null)
        {
            if (node is Text text)
            {
                // Fold every following text sibling into this one.
                if (text.NextSibling is Text)
                {
                    var sb = new System.Text.StringBuilder(text.Data);
                    while (text.NextSibling is Text following)
                    {
                        sb.Append(following.Data);
                        following.Detach();
                    }
                    text.Data = sb.ToString();
                }
                if (text.Data.Length == 0)
                {
                    var after = text.NextSibling;
                    var parent = text.Parent!;
                    text.Detach();
                    node = after ?? (ReferenceEquals(parent, this) ? null : parent.NextSibling ?? Climb(parent, this));
                    continue;
                }
            }
            else if (node.FirstChild is { } child)
            {
                node = child;
                continue;
            }
            node = node.NextSibling ?? Climb(node, this);
        }
    }

    /// <summary>
    /// The descendant elements whose tag name is <paramref name="tagName"/> (ASCII case-insensitive, as
    /// selectors compare it; <c>*</c> matches every element), in document order. Template content is
    /// skipped, as in <see cref="Element.Descendants"/>.
    /// </summary>
    public ImmutableArray<Element> GetElementsByTagName(string tagName)
    {
        ArgumentException.ThrowIfNullOrEmpty(tagName);
        bool all = tagName == "*";
        var result = ImmutableArray.CreateBuilder<Element>();
        var walker = new ElementWalker(this);
        for (var e = walker.Next(); e is not null; e = walker.Next())
            if (all || e.TagName.Equals(tagName, StringComparison.OrdinalIgnoreCase)) result.Add(e);
        return result.DrainToImmutable();
    }

    /// <summary>
    /// The descendant elements that have every class in <paramref name="classNames"/> (separated by HTML
    /// whitespace), in document order. As in browsers and like class selectors, classes compare exactly,
    /// or ASCII case-insensitively when the document is in quirks mode. An empty list matches nothing.
    /// Template content is skipped.
    /// </summary>
    public ImmutableArray<Element> GetElementsByClassName(string classNames)
    {
        ArgumentNullException.ThrowIfNull(classNames);
        var wanted = HtmlUtils.SplitClassList(classNames);
        if (wanted.Length == 0) return ImmutableArray<Element>.Empty;

        bool quirks = (this as Document ?? OwnerDocument) is { IsQuirksMode: true };
        var result = ImmutableArray.CreateBuilder<Element>();
        var walker = new ElementWalker(this);
        for (var e = walker.Next(); e is not null; e = walker.Next())
        {
            if (!e.ReadAttributes.TryGetSpan("class", out var value) || value.IsEmpty) continue;
            bool match = true;
            foreach (var cls in wanted)
            {
                if (!HtmlUtils.AttributeWordContains(value, cls, quirks)) { match = false; break; }
            }
            if (match) result.Add(e);
        }
        return result.DrainToImmutable();
    }

    // Walks the descendant elements of a root in document order, stepping over template content
    // unless the root is the template. Iterative, allocation-free.
    internal struct ElementWalker
    {
        private readonly Node _root;
        private Element? _next;

        public ElementWalker(Node root)
        {
            _root = root;
            _next = FirstElementChildOf(root);
        }

        public Element? Next()
        {
            var current = _next;
            if (current is null) return null;

            // Element-to-element steps only (text and comments are skipped inside the helpers).
            var next = current.IsTemplate ? null : FirstElementChildOf(current);
            Node node = current;
            while (next is null)
            {
                next = NextElementSiblingOf(node);
                if (next is not null) break;
                var parent = node.Parent;
                if (parent is null || ReferenceEquals(parent, _root)) break;
                node = parent;
            }
            _next = next;
            return current;
        }

        private static Element? FirstElementChildOf(Node node)
        {
            for (var c = node.FirstChild; c is not null; c = c.NextSibling)
                if (c is Element e) return e;
            return null;
        }

        private static Element? NextElementSiblingOf(Node node)
        {
            for (var c = node.NextSibling; c is not null; c = c.NextSibling)
                if (c is Element e) return e;
            return null;
        }
    }

    // The next sibling of the nearest ancestor of `node` below `root` that has one, or null.
    private static Node? Climb(Node node, Node root)
    {
        for (var up = node.Parent; up is not null && !ReferenceEquals(up, root); up = up.Parent)
            if (up.NextSibling is { } sibling) return sibling;
        return null;
    }

    private static bool IsIn(Node node, ReadOnlySpan<Node> nodes)
    {
        foreach (var n in nodes) if (ReferenceEquals(n, node)) return true;
        return false;
    }

    private static void ValidateInsertAll(Node parent, ReadOnlySpan<Node> nodes)
    {
        if (parent is Text or Comment or Doctype or ProcessingInstruction)
            throw new InvalidOperationException($"A {parent.NodeType} node cannot have children.");
        foreach (var node in nodes)
        {
            ArgumentNullException.ThrowIfNull(node, nameof(nodes));
            if (node is Document) throw new ArgumentException("A document cannot be a child.", nameof(nodes));
            if (node.Contains(parent)) throw new ArgumentException("A node cannot be inserted into itself or one of its descendants.", nameof(nodes));
        }
    }

    private static void InsertAllBefore(Node parent, ReadOnlySpan<Node> nodes, Node? reference)
    {
        foreach (var node in nodes)
        {
            if (ReferenceEquals(node, reference)) reference = reference.NextSibling;
            parent.InsertBefore(node, reference);
        }
    }
}

public sealed partial class Document
{
    /// <summary>
    /// The first element in document order whose <c>id</c> is exactly <paramref name="id"/>, or null.
    /// Template content is skipped. For many lookups on one document, build a
    /// <see cref="Indexing.DocumentIndex"/> once and use its <c>TryGetById</c>.
    /// </summary>
    public Element? GetElementById(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        var walker = new ElementWalker(this);
        for (var e = walker.Next(); e is not null; e = walker.Next())
            if (e.ReadAttributes.TryGetSpan("id", out var value) && value.SequenceEqual(id)) return e;
        return null;
    }
}

public sealed partial class Element
{
    /// <summary>
    /// Parses <paramref name="html"/> as a fragment and inserts the nodes at <paramref name="position"/>,
    /// as the DOM's <c>insertAdjacentHTML()</c> does. The context of the fragment is this element, or its
    /// parent for <see cref="AdjacentPosition.BeforeBegin"/> and <see cref="AdjacentPosition.AfterEnd"/>
    /// (<c>body</c> when that is <c>html</c>), so <c>&lt;td&gt;</c> works inside a row.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The position is outside this element and it has no parent element.
    /// </exception>
    public void InsertAdjacentHtml(AdjacentPosition position, string html)
    {
        Element context = position is AdjacentPosition.BeforeBegin or AdjacentPosition.AfterEnd
            ? Parent as Element ?? throw new InvalidOperationException("The element has no parent element to insert next to.")
            : this;

        bool htmlContext = context.Namespace == ElementNamespace.Html && (context.TagName is "html" or "");
        var nodes = HtmlParser.ParseFragment(html ?? string.Empty, htmlContext ? "body" : context.TagName,
            htmlContext ? ElementNamespace.Html : context.Namespace, OwnerDocument?.IsQuirksMode ?? false);
        InsertAdjacent(position, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(nodes));
    }

    /// <summary>
    /// Inserts <paramref name="element"/> at <paramref name="position"/> and returns it, or returns null
    /// (and changes nothing) when the position is outside this element and it has no parent, as the DOM's
    /// <c>insertAdjacentElement()</c> does.
    /// </summary>
    public Element? InsertAdjacentElement(AdjacentPosition position, Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (position is AdjacentPosition.BeforeBegin or AdjacentPosition.AfterEnd && Parent is null) return null;
        InsertAdjacent(position, [element]);
        return element;
    }

    /// <summary>
    /// Inserts a text node holding <paramref name="text"/> at <paramref name="position"/>, as the DOM's
    /// <c>insertAdjacentText()</c> does. Does nothing when the position is outside this element and it has no parent element.
    /// </summary>
    public void InsertAdjacentText(AdjacentPosition position, string text)
    {
        if (position is AdjacentPosition.BeforeBegin or AdjacentPosition.AfterEnd && Parent is not Element) return;
        InsertAdjacent(position, [new Text { Data = text ?? string.Empty }]);
    }

    private void InsertAdjacent(AdjacentPosition position, ReadOnlySpan<Node> nodes)
    {
        switch (position)
        {
            case AdjacentPosition.BeforeBegin: Before(nodes); break;
            case AdjacentPosition.AfterBegin: Prepend(nodes); break;
            case AdjacentPosition.BeforeEnd: Append(nodes); break;
            case AdjacentPosition.AfterEnd: After(nodes); break;
            default: throw new ArgumentOutOfRangeException(nameof(position));
        }
    }

    /// <summary>
    /// Adds <paramref name="className"/> when it is missing and removes it when present, or, with
    /// <paramref name="force"/>, adds it (true) or removes it (false). Returns whether the class is there afterwards.
    /// </summary>
    public bool ToggleClass(string className, bool? force = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        bool add = force ?? !HasClass(className);
        if (add) AddClass(className);
        else RemoveClass(className);
        return add;
    }

    /// <summary>
    /// Replaces this element with its children (the children keep their order) and returns the parent,
    /// or null when the element has no parent, in which case nothing changes.
    /// </summary>
    public Node? Unwrap()
    {
        if (Parent is not { } parent) return null;
        while (FirstChild is { } child) parent.InsertBefore(child, this);
        Remove();
        return parent;
    }

    /// <summary>
    /// Replaces this element with <paramref name="html"/> parsed in its parent's context, as setting the
    /// DOM's <c>outerHTML</c> does.
    /// </summary>
    /// <exception cref="InvalidOperationException">The element has no parent element.</exception>
    public void SetOuterHtml(string html)
    {
        InsertAdjacentHtml(AdjacentPosition.BeforeBegin, html);
        Remove();
    }
}
