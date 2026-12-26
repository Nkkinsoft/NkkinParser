using System.Buffers;
using System.Text;

using System;
using System.Collections.Generic;
using System.Linq;

namespace NkkinParser;

/// <summary>The kind of a DOM node.</summary>
public enum NodeType : byte
{
    /// <summary>No node.</summary>
    None,
    /// <summary>A document.</summary>
    Document,
    /// <summary>A start tag element.</summary>
    Element,
    /// <summary>An end tag.</summary>
    EndElement,
    /// <summary>Text.</summary>
    Text,
    /// <summary>A comment.</summary>
    Comment,
    /// <summary>A doctype.</summary>
    Doctype,
    /// <summary>A processing instruction (<c>&lt;?target data&gt;</c>).</summary>
    ProcessingInstruction
}

/// <summary>Base class of all DOM nodes.</summary>
public abstract partial class Node
{
    /// <summary>The kind of this node.</summary>
    public NodeType NodeType { get; init; }
    /// <summary>The parent node, or null.</summary>
    public Node? Parent { get; internal set; }
    /// <summary>The first child, or null.</summary>
    public Node? FirstChild { get; internal set; }
    /// <summary>The last child, or null.</summary>
    public Node? LastChild { get; internal set; }
    /// <summary>The next sibling, or null.</summary>
    public Node? NextSibling { get; internal set; }
    /// <summary>The previous sibling, or null.</summary>
    public Node? PreviousSibling { get; internal set; }

    /// <summary>This node serialized as HTML, including the node itself.</summary>
    public string OuterHtml => HtmlSerializer.Serialize(this, true);
    /// <summary>The concatenated text of this node and its descendants.</summary>
    public virtual string TextContent => string.Empty;

    /// <summary>The parent if it is an element, otherwise null.</summary>
    public Element? ParentElement => Parent as Element;

    /// <summary>The next sibling that is an element, or null.</summary>
    public Element? NextElementSibling
    {
        get
        {
            for (var n = NextSibling; n != null; n = n.NextSibling)
                if (n is Element e) return e;
            return null;
        }
    }

    /// <summary>The previous sibling that is an element, or null.</summary>
    public Element? PreviousElementSibling
    {
        get
        {
            for (var n = PreviousSibling; n != null; n = n.PreviousSibling)
                if (n is Element e) return e;
            return null;
        }
    }

    /// <summary>The document this node belongs to, or null if it is not attached to one.</summary>
    public Document? OwnerDocument
    {
        get
        {
            Node node = this;
            while (node.Parent is { } parent) node = parent;
            return node as Document;
        }
    }

    /// <summary>The child nodes, in order. Do not modify the tree while enumerating.</summary>
    public IEnumerable<Node> ChildNodes
    {
        get
        {
            for (var child = FirstChild; child != null; child = child.NextSibling)
                yield return child;
        }
    }

    /// <summary>True if this node has at least one child.</summary>
    public bool HasChildNodes => FirstChild is not null;

    /// <summary>True if <paramref name="other"/> is this node or one of its descendants.</summary>
    public bool Contains(Node? other)
    {
        for (var node = other; node != null; node = node.Parent)
            if (ReferenceEquals(node, this)) return true;
        return false;
    }

    /// <summary>
    /// Appends <paramref name="child"/> as the last child, first detaching it from wherever it is.
    /// Throws if the result would not be a tree (a node inside itself, a document as a child, or
    /// children under a text, comment or doctype node).
    /// </summary>
    public void AppendChild(Node child)
    {
        ValidateInsert(child);
        var oldDocument = child.Parent as Document;
        MarkIndexesForMove(child);
        AppendChildUnchecked(child);
        if (oldDocument is not null && !ReferenceEquals(oldDocument, this))
            oldDocument.RefreshDocumentElement();
        (this as Document)?.RefreshDocumentElement();
    }

    /// <summary>
    /// Inserts <paramref name="child"/> before <paramref name="reference"/> (a child of this node), or
    /// appends it when <paramref name="reference"/> is null. The child is first detached from its old position.
    /// </summary>
    public void InsertBefore(Node child, Node? reference)
    {
        ValidateInsert(child);
        var oldDocument = child.Parent as Document;
        if (reference is not null && !ReferenceEquals(reference.Parent, this))
            throw new ArgumentException("The reference node is not a child of this node.", nameof(reference));
        if (ReferenceEquals(reference, child)) return;
        MarkIndexesForMove(child);
        if (reference is null) AppendChildUnchecked(child);
        else InsertBeforeUnchecked(child, reference);
        if (oldDocument is not null && !ReferenceEquals(oldDocument, this))
            oldDocument.RefreshDocumentElement();
        (this as Document)?.RefreshDocumentElement();
    }

    /// <summary>Removes <paramref name="child"/> from this node's children.</summary>
    public void RemoveChild(Node child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (!ReferenceEquals(child.Parent, this))
            throw new ArgumentException("The node is not a child of this node.", nameof(child));
        child.Remove();
    }

    /// <summary>Removes all children.</summary>
    public void RemoveAllChildren()
    {
        // Also invalidate an empty container: InnerHtml replaces its children through the
        // parser's unchecked append path after this call.
        MarkIndexDirtyIfIndexed();
        while (FirstChild is { } child) child.Detach();
        (this as Document)?.RefreshDocumentElement();
    }

    /// <summary>Detaches this node (and its subtree) from its parent. Does nothing if it has no parent.</summary>
    public void Remove()
    {
        var parent = Parent;
        // Only elements are indexed; removing text or a comment leaves every lookup unchanged.
        if (this is Element { IsIndexed: true }) parent?.MarkIndexDirty();
        Detach();
        (parent as Document)?.RefreshDocumentElement();
    }

    /// <summary>Puts <paramref name="replacement"/> where this node is and detaches this node.</summary>
    public void ReplaceWith(Node replacement)
    {
        ArgumentNullException.ThrowIfNull(replacement);
        if (ReferenceEquals(replacement, this)) return;
        var parent = Parent ?? throw new InvalidOperationException("The node has no parent.");
        parent.InsertBefore(replacement, this);
        Remove();
    }

    /// <summary>
    /// Copies this node. With <paramref name="deep"/> the whole subtree is copied (iteratively, so deep
    /// trees are fine). The copy has no parent.
    /// </summary>
    public Node CloneNode(bool deep = true)
    {
        var copy = CloneSelf();
        if (!deep || FirstChild is null) return copy;

        var pending = new Stack<(Node Source, Node Target)>();
        pending.Push((this, copy));
        while (pending.Count > 0)
        {
            var (source, target) = pending.Pop();
            for (var child = source.FirstChild; child != null; child = child.NextSibling)
            {
                var childCopy = child.CloneSelf();
                target.AppendChildUnchecked(childCopy);
                if (child.FirstChild is not null) pending.Push((child, childCopy));
            }
        }
        (copy as Document)?.RefreshDocumentElement();
        return copy;
    }

    private protected abstract Node CloneSelf();

    private void ValidateInsert(Node child)
    {
        ArgumentNullException.ThrowIfNull(child);
        if (child is Document) throw new ArgumentException("A document cannot be a child.", nameof(child));
        if (this is Text or Comment or Doctype or ProcessingInstruction) throw new InvalidOperationException($"A {NodeType} node cannot have children.");
        if (child.Contains(this)) throw new ArgumentException("A node cannot be inserted into itself or one of its descendants.", nameof(child));
    }

    // Public edits invalidate indexes. The parser's unchecked construction paths deliberately
    // stay independent of mutation tracking so parsing deep trees does not take O(depth) per node.
    // Finding the document is an O(depth) walk, so edits skip it when no current index snapshot can
    // list the node. Each snapshot stamps the elements it lists (Element.IndexStamp), and the
    // document marks its newest stamp stale whenever its version moves on. An element without a
    // live stamp is outside any document, was put there after the newest snapshot (that insertion
    // already moved the version on), or belongs to a document that is already out of date: in each
    // case every snapshot is stale already, so a run of edits walks to the document once.
    internal void MarkIndexDirty() => OwnerDocument?.InvalidateIndexes();

    internal void MarkIndexDirtyIfIndexed()
    {
        if (this is Document document) document.InvalidateIndexes();
        else if (this is Element { IsIndexed: true }) MarkIndexDirty();
    }

    // Moving an element changes the ranks and lookups of the document it leaves and of the one it joins.
    private void MarkIndexesForMove(Node child)
    {
        if (child is not Element element) return;
        if (element.IsIndexed) child.Parent?.MarkIndexDirty();
        MarkIndexDirtyIfIndexed();
    }

    // Fast paths for the parser: no validation (it only builds valid trees) and no O(depth) walks.
    internal virtual void AppendChildUnchecked(Node child)
    {
        if (child.Parent != null) child.Detach();

        child.Parent = this;
        if (LastChild is null)
        {
            FirstChild = LastChild = child;
        }
        else
        {
            child.PreviousSibling = LastChild;
            LastChild.NextSibling = child;
            LastChild = child;
        }
    }

    internal virtual void InsertBeforeUnchecked(Node child, Node reference)
    {
        if (reference == null)
        {
            AppendChildUnchecked(child);
            return;
        }

        child.Detach();
        child.Parent = this;
        child.NextSibling = reference;
        child.PreviousSibling = reference.PreviousSibling;

        if (reference.PreviousSibling == null)
        {
            FirstChild = child;
        }
        else
        {
            reference.PreviousSibling.NextSibling = child;
        }

        reference.PreviousSibling = child;
    }

    internal void Detach()
    {
        if (Parent == null) return;
        if (Parent.FirstChild == this) Parent.FirstChild = NextSibling;
        if (Parent.LastChild == this) Parent.LastChild = PreviousSibling;
        if (NextSibling != null) NextSibling.PreviousSibling = PreviousSibling;
        if (PreviousSibling != null) PreviousSibling.NextSibling = NextSibling;
        Parent = null;
        NextSibling = null;
        PreviousSibling = null;
    }

    // Clears node-graph links before a pooled instance is handed out for reuse (see
    // ArenaAllocator's opt-in node pooling), so it doesn't leak references into whatever
    // tree it previously belonged to. Subclasses override to also clear their own data.
    internal virtual void ResetForPool()
    {
        Parent = null;
        FirstChild = null;
        LastChild = null;
        NextSibling = null;
        PreviousSibling = null;
    }
}

/// <summary>The root of a parsed document.</summary>
public sealed partial class Document : Node
{
    /// <summary>The root html element, or null.</summary>
    public Element? DocumentElement { get; internal set; }

    // DOM mutations are not thread-safe; this version identifies a completed tree state for
    // indexes, including direct changes through Element.Attributes.
    internal long IndexVersion { get; private set; }
    // The stamp of the newest index snapshot; it goes stale with the version.
    internal IndexStamp? LatestIndexStamp;
    internal void InvalidateIndexes()
    {
        IndexVersion++;
        if (LatestIndexStamp is { } stamp) stamp.Stale = true;
    }

    /// <summary>Creates an empty document.</summary>
    public Document() => NodeType = NodeType.Document;

    /// <summary>
    /// The address the document was loaded from, used to resolve relative URLs (together with any
    /// <c>&lt;base href&gt;</c>). Set by <see cref="HtmlLoader"/>; set it yourself for HTML parsed from a string.
    /// </summary>
    public Uri? BaseUri { get; set; }

    internal bool IsQuirksMode { get; set; }

    internal override void AppendChildUnchecked(Node child)
    {
        base.AppendChildUnchecked(child);
        if (child is Element ele && DocumentElement == null)
        {
            DocumentElement = ele;
        }
    }

    // After an edit: the document element is the first element child.
    internal void RefreshDocumentElement()
    {
        Element? first = null;
        for (var child = FirstChild; child != null; child = child.NextSibling)
            if (child is Element e) { first = e; break; }
        DocumentElement = first;
    }

    /// <summary>The <c>head</c> element, or null.</summary>
    public Element? Head => FindRootChild("head");

    /// <summary>The <c>body</c> element, or null.</summary>
    public Element? Body => FindRootChild("body");

    /// <summary>The text of the first <c>title</c> element (whitespace-collapsed), or an empty string.</summary>
    public string Title
    {
        get
        {
            var title = Head is { } head ? FirstDescendant(head, "title") : null;
            title ??= DocumentElement is { } root ? FirstDescendant(root, "title") : null;
            return title is null ? string.Empty : TextNormalizer.NormalizeHtml(title.TextContent);
        }
    }

    /// <summary>Creates a detached HTML element (tag name lower-cased). Attach it with <see cref="Node.AppendChild"/>.</summary>
    public Element CreateElement(string tagName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tagName);
        return new Element { TagName = tagName.ToLowerInvariant() };
    }

    /// <summary>Creates a detached text node.</summary>
    public Text CreateTextNode(string data) => new() { Data = data ?? string.Empty };

    /// <summary>Creates a detached comment node.</summary>
    public Comment CreateComment(string data) => new() { Data = data ?? string.Empty };

    /// <summary>
    /// Resolves <paramref name="url"/> against the document's base URL: the first <c>&lt;base href&gt;</c>
    /// (itself resolved against <see cref="BaseUri"/>), else <see cref="BaseUri"/>. Returns null when
    /// the URL is relative and there is no base to resolve it against, or when it is malformed.
    /// </summary>
    public Uri? ResolveUrl(string? url) => ResolveUrlWithBase(url, GetEffectiveBaseUri());

    internal Uri? GetEffectiveBaseUri() => GetBaseElementUri() ?? BaseUri;

    internal static Uri? ResolveUrlWithBase(string? url, Uri? baseUri)
    {
        if (url is null) return null;
        var trimmed = url.Trim();
        if (trimmed.Length == 0) return baseUri;

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute) && !IsUnixPathMisread(trimmed, absolute)) return absolute;
        if (baseUri is null) return null;
        return Uri.TryCreate(baseUri, trimmed, out var resolved) ? resolved : null;
    }

    // System.Uri reads "/path" (on Unix) and "//host/path" (everywhere) as file:// URIs; in HTML they are
    // a path and a scheme-relative URL to resolve against the base. Only an explicit "file:" is a file URL.
    private static bool IsUnixPathMisread(string text, Uri uri) => uri.IsFile && !text.StartsWith("file:", StringComparison.OrdinalIgnoreCase);

    private Uri? GetBaseElementUri()
    {
        var head = Head;
        if (head is null) return null;
        var baseElement = FirstDescendant(head, "base", requireAttribute: "href");
        if (baseElement is null) return null;
        var href = baseElement.ReadAttributes.Get("href").Trim();
        if (Uri.TryCreate(href, UriKind.Absolute, out var absolute) && !IsUnixPathMisread(href, absolute)) return absolute;
        return BaseUri is not null && Uri.TryCreate(BaseUri, href, out var resolved) ? resolved : null;
    }

    private Element? FindRootChild(string tagName)
    {
        for (var child = DocumentElement?.FirstChild; child != null; child = child.NextSibling)
            if (child is Element { Namespace: ElementNamespace.Html } e && e.TagName == tagName) return e;
        return null;
    }

    private static Element? FirstDescendant(Element root, string tagName, string? requireAttribute = null)
    {
        foreach (var e in root.Descendants())
        {
            if (e.TagName == tagName && e.Namespace == ElementNamespace.Html && (requireAttribute is null || e.ReadAttributes.Contains(requireAttribute)))
                return e;
        }
        return null;
    }

    private protected override Node CloneSelf() => new Document { BaseUri = BaseUri, IsQuirksMode = IsQuirksMode };

    internal override void ResetForPool()
    {
        base.ResetForPool();
        DocumentElement = null;
        InvalidateIndexes();
        LatestIndexStamp = null;
        BaseUri = null;
        IsQuirksMode = false;
    }
}

/// <summary>An HTML element.</summary>
public sealed partial class Element : Node
{
    /// <summary>The tag name: lower-cased for HTML elements, with the camelCase spelling restored for SVG elements such as <c>foreignObject</c>.</summary>
    public string TagName
    {
        get => _tagName;
        set
        {
            if (string.Equals(_tagName, value, StringComparison.Ordinal)) return;
            _tagName = value;
            if (IsIndexed) MarkIndexDirty();
        }
    }
    private string _tagName = string.Empty;

    // The stamp of the newest DocumentIndex snapshot that listed this element. Edits to an element
    // without a live stamp need not look for an index to invalidate (see Node.MarkIndexDirty).
    internal IndexStamp? IndexStamp;
    internal bool IsIndexed => IndexStamp is { Stale: false };
    /// <summary>Whether this is an HTML, SVG or MathML element.</summary>
    public ElementNamespace Namespace { get; internal set; }

    /// <summary>
    /// True for an HTML <c>&lt;template&gt;</c>. Its children are its "content": inert, as in a browser, so
    /// document-level queries, <see cref="Indexing.DocumentIndex"/> and an ancestor's <see cref="TextContent"/>
    /// skip them. Query the template element itself (or read <see cref="InnerHtml"/>) to reach them.
    /// </summary>
    public bool IsTemplate => Namespace == ElementNamespace.Html && TagName == "template";
    /// <summary>The element's attributes.</summary>
    public AttributeCollection Attributes =>
        _attributes ?? Interlocked.CompareExchange(ref _attributes, new AttributeCollection(this), null) ?? _attributes;

    // Created on first use: about a third of the elements of a typical page have no attributes.
    private AttributeCollection? _attributes;

    // The attributes for reading only: never allocates, and must never be written to.
    internal AttributeCollection ReadAttributes => _attributes ?? AttributeCollection.Empty;

    /// <summary>Creates an element.</summary>
    public Element() => NodeType = NodeType.Element;

    /// <summary>
    /// The children serialized as HTML. Setting it replaces the children with <paramref name="value"/>
    /// parsed as this element's content (see <see cref="HtmlParser.ParseFragment(string, string)"/>), as in a browser.
    /// </summary>
    public string InnerHtml
    {
        get => HtmlSerializer.Serialize(this, false);
        set
        {
            var nodes = HtmlParser.ParseFragment(value ?? string.Empty, TagName.Length == 0 ? "body" : TagName, Namespace, OwnerDocument?.IsQuirksMode ?? false);
            RemoveAllChildren();
            foreach (var node in nodes) AppendChildUnchecked(node);
        }
    }

    /// <summary>The <c>id</c> attribute, or an empty string. Setting it adds or replaces the attribute.</summary>
    public string Id
    {
        get => ReadAttributes.Get("id");
        set => SetAttribute("id", value);
    }

    /// <summary>The raw <c>class</c> attribute, or an empty string. Setting it adds or replaces the attribute.</summary>
    public string ClassName
    {
        get => ReadAttributes.Get("class");
        set => SetAttribute("class", value);
    }

    /// <summary>The individual class names, split on HTML whitespace (duplicates removed, order kept).</summary>
    public IReadOnlyList<string> ClassList
    {
        get
        {
            if (!ReadAttributes.TryGetSpan("class", out var value) || value.IsEmpty) return [];
            var parts = HtmlUtils.SplitClassList(value.ToString());
            return parts.Length < 2 ? parts : parts.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }
    }

    /// <summary>True if the <c>class</c> attribute contains <paramref name="className"/> (case-insensitive, like the selector engine).</summary>
    public bool HasClass(string className) =>
        ReadAttributes.TryGetSpan("class", out var value) && HtmlUtils.ClassListContains(value, className, StringComparison.OrdinalIgnoreCase);

    /// <summary>Adds <paramref name="className"/> to the <c>class</c> attribute if it is not there yet.</summary>
    public void AddClass(string className)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        if (HasClass(className)) return;
        var current = ClassName;
        SetAttribute("class", current.Length == 0 ? className : current.TrimEnd() + " " + className);
    }

    /// <summary>Removes every occurrence of <paramref name="className"/> from the <c>class</c> attribute.</summary>
    public void RemoveClass(string className)
    {
        if (!HasClass(className)) return;
        var kept = HtmlUtils.SplitClassList(ClassName).Where(c => !c.Equals(className, StringComparison.OrdinalIgnoreCase));
        SetAttribute("class", string.Join(' ', kept));
    }

    /// <summary>The value of attribute <paramref name="name"/> (case-insensitive), or null if it is absent.</summary>
    public string? GetAttribute(string name) => ReadAttributes.TryGetValue(name, out var value) ? value : null;

    /// <summary>True if the element has attribute <paramref name="name"/> (case-insensitive).</summary>
    public bool HasAttribute(string name) => ReadAttributes.Contains(name);

    /// <summary>Adds or replaces an attribute. HTML attribute names are stored lower-cased, as the parser does.</summary>
    public void SetAttribute(string name, string? value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        Attributes.Set(Namespace == ElementNamespace.Html ? name.ToLowerInvariant() : name, value ?? string.Empty);
    }

    /// <summary>Removes attribute <paramref name="name"/>; returns false if it was absent.</summary>
    public bool RemoveAttribute(string name) => _attributes?.Remove(name) ?? false;

    /// <summary>The child elements, in order (text and comments skipped).</summary>
    public IEnumerable<Element> Children
    {
        get
        {
            for (var child = FirstChild; child != null; child = child.NextSibling)
                if (child is Element e) yield return e;
        }
    }

    /// <summary>The number of child elements.</summary>
    public int ChildElementCount
    {
        get
        {
            int count = 0;
            for (var child = FirstChild; child != null; child = child.NextSibling)
                if (child is Element) count++;
            return count;
        }
    }

    /// <summary>The first child element, or null.</summary>
    public Element? FirstElementChild
    {
        get
        {
            for (var child = FirstChild; child != null; child = child.NextSibling)
                if (child is Element e) return e;
            return null;
        }
    }

    /// <summary>The last child element, or null.</summary>
    public Element? LastElementChild
    {
        get
        {
            for (var child = LastChild; child != null; child = child.PreviousSibling)
                if (child is Element e) return e;
            return null;
        }
    }

    /// <summary>
    /// Every descendant element in document order (iterative, so deep trees are fine). Template content
    /// is included only when this element is the template itself, matching how queries treat it.
    /// </summary>
    public IEnumerable<Element> Descendants()
    {
        Node? node = FirstChild;
        while (node != null)
        {
            Node? next = null;
            if (node is Element e)
            {
                yield return e;
                if (!e.IsTemplate) next = e.FirstChild;
            }

            if (next == null)
            {
                while (node != null && !ReferenceEquals(node, this) && node.NextSibling == null) node = node.Parent;
                if (node == null || ReferenceEquals(node, this)) yield break;
                next = node.NextSibling;
            }
            node = next;
        }
    }

    /// <summary>The ancestor elements, nearest first.</summary>
    public IEnumerable<Element> Ancestors()
    {
        for (var parent = Parent as Element; parent != null; parent = parent.Parent as Element)
            yield return parent;
    }

    /// <summary>True if this element matches <paramref name="selector"/> (inside it, <c>:scope</c> is this element).</summary>
    public bool Matches(string selector) => DocumentExtensions.Compile(selector).MatchesScoped(this, this);

    /// <summary>This element or its nearest ancestor that matches <paramref name="selector"/>, or null.</summary>
    public Element? Closest(string selector)
    {
        var compiled = DocumentExtensions.Compile(selector);
        for (Element? e = this; e != null; e = e.Parent as Element)
            if (compiled.MatchesScoped(e, this)) return e;
        return null;
    }

    /// <summary>
    /// Resolves the URL in attribute <paramref name="attributeName"/> (for example <c>href</c> or <c>src</c>)
    /// against the owning document's base URL. Null when the attribute is absent, the element is not in
    /// a document with a base URL and the value is relative, or the value is malformed.
    /// </summary>
    public Uri? ResolveUrl(string attributeName = "href")
    {
        var value = GetAttribute(attributeName);
        if (value is null) return null;
        var document = OwnerDocument;
        if (document is not null) return document.ResolveUrl(value);
        var trimmed = value.Trim();
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var absolute) &&
               (!absolute.IsFile || trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
            ? absolute
            : null;
    }

    /// <summary>Replaces all children with a single text node holding <paramref name="text"/> (or nothing when empty).</summary>
    public void SetTextContent(string? text)
    {
        RemoveAllChildren();
        if (!string.IsNullOrEmpty(text)) AppendChildUnchecked(new Text { Data = text });
    }

    private protected override Node CloneSelf()
    {
        var copy = new Element { TagName = TagName, Namespace = Namespace };
        var source = ReadAttributes;
        for (int i = 0; i < source.Count; i++)
            copy.Attributes.Add(source.GetNameAt(i), source.GetValueSpanAt(i));
        return copy;
    }

    // Iterative (no recursion): input nested tens of thousands of levels deep must not be able
    // to overflow the stack.
    /// <summary>The concatenated text of this element's descendants.</summary>
    public override string TextContent
    {
        get
        {
            var first = FirstChild;
            if (first is null) return string.Empty;
            if (first is Text only && first.NextSibling is null) return only.Data;

            var sb = new StringBuilder();
            Node? node = first;
            while (node is not null)
            {
                if (node is Text text)
                {
                    sb.Append(text.Data);
                }
                else if (node is Element { IsTemplate: false } && node.FirstChild is { } child)
                {
                    node = child;
                    continue;
                }

                while (node.NextSibling is null)
                {
                    node = node.Parent!;
                    if (ReferenceEquals(node, this)) return sb.ToString();
                }
                node = node.NextSibling;
            }
            return sb.ToString();
        }
    }

    internal override void ResetForPool()
    {
        base.ResetForPool();
        IndexStamp = null;
        TagName = string.Empty;
        Namespace = ElementNamespace.Html;
        _attributes?.Clear();
    }
}

/// <summary>A text node.</summary>
public sealed class Text : Node
{
    /// <summary>The text.</summary>
    public string Data { get; set; } = string.Empty;
    /// <summary>Creates a text node.</summary>
    public Text() => NodeType = NodeType.Text;
    /// <summary>The text of this node.</summary>
    public override string TextContent => Data;

    private protected override Node CloneSelf() => new Text { Data = Data };

    internal override void ResetForPool()
    {
        base.ResetForPool();
        Data = string.Empty;
    }
}

/// <summary>A comment node.</summary>
public sealed class Comment : Node
{
    /// <summary>The comment text without delimiters.</summary>
    public string Data { get; set; } = string.Empty;
    /// <summary>Creates a comment node.</summary>
    public Comment() => NodeType = NodeType.Comment;

    private protected override Node CloneSelf() => new Comment { Data = Data };

    internal override void ResetForPool()
    {
        base.ResetForPool();
        Data = string.Empty;
    }
}

/// <summary>A document type node.</summary>
public sealed class Doctype : Node
{
    /// <summary>The lower-cased doctype name.</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>The public identifier (<c>PUBLIC "..."</c>), or an empty string when there is none.</summary>
    public string PublicId { get; set; } = string.Empty;
    /// <summary>The system identifier (the URL after <c>PUBLIC</c> or <c>SYSTEM</c>), or an empty string when there is none.</summary>
    public string SystemId { get; set; } = string.Empty;
    /// <summary>Creates a doctype node.</summary>
    public Doctype() => NodeType = NodeType.Doctype;

    private protected override Node CloneSelf() => new Doctype { Name = Name, PublicId = PublicId, SystemId = SystemId };

    internal override void ResetForPool()
    {
        base.ResetForPool();
        Name = string.Empty;
        PublicId = string.Empty;
        SystemId = string.Empty;
    }
}

/// <summary>
/// A processing instruction such as <c>&lt;?php echo 1 ?&gt;</c>. HTML parsers create one for
/// <c>&lt;?target data&gt;</c> (a target of <c>xml</c> or <c>xml-stylesheet</c> stays a comment).
/// </summary>
public sealed class ProcessingInstruction : Node
{
    /// <summary>The target: the name right after <c>&lt;?</c>.</summary>
    public string Target { get; set; } = string.Empty;
    /// <summary>The data after the target, without the closing <c>?&gt;</c>.</summary>
    public string Data { get; set; } = string.Empty;
    /// <summary>Creates a processing instruction node.</summary>
    public ProcessingInstruction() => NodeType = NodeType.ProcessingInstruction;

    private protected override Node CloneSelf() => new ProcessingInstruction { Target = Target, Data = Data };

    internal override void ResetForPool()
    {
        base.ResetForPool();
        Target = string.Empty;
        Data = string.Empty;
    }
}

/// <summary>A single attribute as returned by enumeration.</summary>
public readonly record struct HtmlAttribute(string Name, string Value);

// Value text lives in one shared char[] and is addressed by (start, length) rather than by
// Memory<char> slices: slices would keep pointing at the old array after the buffer grows.
internal readonly record struct StoredAttribute(string Name, int Start, int Length);

/// <summary>The attributes of an element, in source order.</summary>
public class AttributeCollection : IEnumerable<HtmlAttribute>
{
    private const int MaxRetainedValueChars = 4096;

    // Shared stand-in for an element that has no attribute collection yet; only ever read.
    internal static readonly AttributeCollection Empty = new();

    private readonly Element? _owner;

    /// <summary>Creates a standalone attribute collection.</summary>
    public AttributeCollection() { }

    internal AttributeCollection(Element owner) => _owner = owner;

    private void InvalidateIfIndexed(string? name)
    {
        if (_owner is { IsIndexed: true } &&
            (string.Equals(name, "id", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(name, "class", StringComparison.OrdinalIgnoreCase)))
            _owner.MarkIndexDirty();
    }

    private StoredAttribute[] _items = [];
    private int _count;

    // All attribute values, concatenated. Allocated on first non-empty value, sized to fit.
    private char[] _values = [];
    private int _valuePos;

    /// <summary>Number of attributes.</summary>
    public int Count => _count;

    /// <summary>Appends an attribute, copying <paramref name="value"/> into the collection's own storage.</summary>
    public void Add(string name, ReadOnlySpan<char> value)
    {
        if (_count == _items.Length)
            Array.Resize(ref _items, _items.Length == 0 ? 4 : _items.Length * 2);

        int len = value.Length;
        if (len > 0)
        {
            if (_valuePos + len > _values.Length)
                Array.Resize(ref _values, Math.Max(_valuePos + len, Math.Max(32, _values.Length * 2)));
            value.CopyTo(_values.AsSpan(_valuePos));
        }

        _items[_count++] = new StoredAttribute(name, _valuePos, len);
        _valuePos += len;
        InvalidateIfIndexed(name);
    }

    /// <summary>Appends an attribute.</summary>
    public void Add(string name, string value) => Add(name, value.AsSpan());

    /// <summary>Gets the name and value at <paramref name="index"/>.</summary>
    public (string Name, string Value) GetAt(int index)
    {
        if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
        var stored = _items[index];
        return (stored.Name, new string(_values, stored.Start, stored.Length));
    }

    internal string GetNameAt(int index) => _items[index].Name;

    internal void SetNameAt(int index, string name)
    {
        InvalidateIfIndexed(_items[index].Name);
        _items[index] = _items[index] with { Name = name };
        InvalidateIfIndexed(name);
    }

    internal ReadOnlySpan<char> GetValueSpanAt(int index)
    {
        var stored = _items[index];
        return new ReadOnlySpan<char>(_values, stored.Start, stored.Length);
    }

    /// <inheritdoc/>
    public IEnumerator<HtmlAttribute> GetEnumerator()
    {
        for (int i = 0; i < _count; i++)
        {
            var s = _items[i];
            yield return new HtmlAttribute(s.Name, new string(_values, s.Start, s.Length));
        }
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    private int IndexOf(string name)
    {
        for (int i = 0; i < _count; i++)
        {
            // Names from the parser are interned, so the reference check settles most lookups.
            string stored = _items[i].Name;
            if (ReferenceEquals(stored, name) || string.Equals(stored, name, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        return -1;
    }

    // Replaces the contents with a copy of `source` whose arrays are exactly as long as needed. The
    // parser reads each tag's attributes into one reused scratch collection and then copies them here,
    // instead of growing every element's arrays from 4 slots and 32 chars.
    internal void AssignExact(AttributeCollection source)
    {
        int count = source._count;
        if (count == 0)
        {
            Clear();
            return;
        }

        var items = new StoredAttribute[count];
        Array.Copy(source._items, items, count);
        _items = items;
        _count = count;
        _values = source._valuePos == 0 ? [] : source._values.AsSpan(0, source._valuePos).ToArray();
        _valuePos = source._valuePos;
        if (_owner is { IsIndexed: true }) _owner.MarkIndexDirty();
    }

    /// <summary>Gets the value of <paramref name="name"/> (case-insensitive).</summary>
    public bool TryGetValue(string name, out string value)
    {
        int i = IndexOf(name);
        value = i < 0 ? string.Empty : new string(_values, _items[i].Start, _items[i].Length);
        return i >= 0;
    }

    /// <summary>Gets the value of <paramref name="name"/> (case-insensitive), or null if absent.</summary>
    public string? this[string name] => TryGetValue(name, out var value) ? value : null;

    /// <summary>Adds an attribute, or replaces the value of an existing one (matched case-insensitively) in place.</summary>
    public void Set(string name, ReadOnlySpan<char> value)
    {
        ArgumentNullException.ThrowIfNull(name);
        int i = IndexOf(name);
        if (i < 0)
        {
            Add(name, value);
            return;
        }

        InvalidateIfIndexed(name);
        ref var stored = ref _items[i];
        if (value.Length <= stored.Length)
        {
            // Fits where the old value was.
            value.CopyTo(_values.AsSpan(stored.Start));
            stored = stored with { Length = value.Length };
            return;
        }

        // Append the new value; compact first if most of the buffer is dead space from earlier edits.
        if (_valuePos > 64 && LiveValueChars() * 2 < _valuePos) Compact();
        if (_valuePos + value.Length > _values.Length)
            Array.Resize(ref _values, Math.Max(_valuePos + value.Length, Math.Max(32, _values.Length * 2)));
        value.CopyTo(_values.AsSpan(_valuePos));
        _items[i] = stored with { Start = _valuePos, Length = value.Length };
        _valuePos += value.Length;
    }

    /// <summary>Adds an attribute, or replaces the value of an existing one.</summary>
    public void Set(string name, string value) => Set(name, (value ?? string.Empty).AsSpan());

    /// <summary>Removes the attribute called <paramref name="name"/> (case-insensitive); returns false if absent.</summary>
    public bool Remove(string name)
    {
        int i = IndexOf(name);
        if (i < 0) return false;
        Array.Copy(_items, i + 1, _items, i, _count - i - 1);
        _items[--_count] = default;
        InvalidateIfIndexed(name);
        return true;
    }

    private int LiveValueChars()
    {
        int total = 0;
        for (int i = 0; i < _count; i++) total += _items[i].Length;
        return total;
    }

    private void Compact()
    {
        var packed = new char[Math.Max(32, LiveValueChars() * 2)];
        int pos = 0;
        for (int i = 0; i < _count; i++)
        {
            ref var stored = ref _items[i];
            Array.Copy(_values, stored.Start, packed, pos, stored.Length);
            _items[i] = stored with { Start = pos };
            pos += stored.Length;
        }
        _values = packed;
        _valuePos = pos;
    }

    /// <summary>True if an attribute called <paramref name="name"/> (case-insensitive) exists.</summary>
    public bool Contains(string name) => IndexOf(name) >= 0;

    /// <summary>Gets the value of <paramref name="name"/> (case-insensitive), or an empty string if absent.</summary>
    public string Get(string name)
    {
        int i = IndexOf(name);
        return i < 0 ? string.Empty : new string(_values, _items[i].Start, _items[i].Length);
    }

    // Allocation-free lookup used by the selector engine.
    internal bool TryGetSpan(string name, out ReadOnlySpan<char> value)
    {
        int i = IndexOf(name);
        if (i < 0)
        {
            value = default;
            return false;
        }
        value = GetValueSpanAt(i);
        return true;
    }

    /// <summary>Removes all attributes.</summary>
    public void Clear()
    {
        if (_count != 0 && _owner is { IsIndexed: true }) _owner.MarkIndexDirty();
        Array.Clear(_items, 0, _count); // drop name references
        _count = 0;
        _valuePos = 0;
        if (_values.Length > MaxRetainedValueChars) _values = [];
    }
}

/// <summary>Shared by the elements one index snapshot listed; stale once their document changes.</summary>
internal sealed class IndexStamp
{
    public bool Stale;
}
