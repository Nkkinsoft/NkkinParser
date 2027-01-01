using NkkinParser.Indexing;
using System.Collections.Immutable;

namespace NkkinParser.Selectors;

/// <summary>
/// A parsed, document-independent selector list. Safe to share and cache globally by selector
/// text alone: matching against a specific Document/DocumentIndex happens per call, not at
/// construction, so one instance can be reused across documents without matching against a
/// stale document or index.
/// </summary>
public sealed class CompiledSelector
{
    private readonly Selector[] _roots;
    private readonly bool _cachePositions;
    // The subject (rightmost) tag of each branch, or null when the branch accepts any tag: checked
    // before a branch is tried, so a list such as "h1, h2, h3" costs a few string compares per element.
    private readonly string?[] _subjectTags;
    // Whether any branch (or selector list inside :is/:not/:has/...) has a class or id: only then does
    // matching need the document's quirks mode, where those compare ASCII case-insensitively.
    private readonly bool _usesClassOrId;

    /// <summary>Parses <paramref name="selector"/> (a comma-separated selector list).</summary>
    public CompiledSelector(string selector) : this(CssSelectorParser.ParseList(selector.AsSpan()))
    {
        ArgumentNullException.ThrowIfNull(selector);
    }

    // The parsed branches (read by the streaming matcher to check what it can evaluate).
    internal Selector[] Roots => _roots;

    internal CompiledSelector(Selector[] roots)
    {
        _roots = roots;
        _cachePositions = UsesSiblingPositions(roots);
        _usesClassOrId = UsesClassOrId(roots);
        _subjectTags = new string?[roots.Length];
        for (int i = 0; i < roots.Length; i++)
            _subjectTags[i] = roots[i].Compound.TagName is { Length: > 0 } tag && tag != "*" ? tag : null;
    }

    private static bool UsesClassOrId(Selector[] roots)
    {
        foreach (var root in roots)
        {
            for (Selector? branch = root; branch is not null; branch = branch.Next)
            {
                var compound = branch.Compound;
                if (compound.Classes.Length > 0 || !string.IsNullOrEmpty(compound.Id)) return true;
                foreach (var attr in compound.Attributes)
                    if (attr.IdSelector) return true;
                foreach (var pc in compound.PseudoClasses)
                    if (pc.InnerSelectors is { } inner && UsesClassOrId(inner)) return true;
            }
        }
        return false;
    }

    // Class and id selectors compare ASCII case-insensitively in a quirks-mode document (no or an old
    // DOCTYPE) and exactly otherwise, as in browsers. An element outside any document is in no-quirks mode.
    private bool InQuirksDocument(Node node) => _usesClassOrId && node.OwnerDocument is { IsQuirksMode: true };

    // A query-local context when the query needs one: for sibling positions, or to carry quirks mode.
    // Without sibling positions the context holds nothing but the mode, so one shared instance does.
    private MatchContext? NewContext(bool quirks) =>
        _cachePositions ? new MatchContext { Mode = quirks ? QuirksMode.Quirks : QuirksMode.NoQuirks }
        : quirks ? MatchContext.QuirksOnly : null;

    // For a single match (Element.Matches): the mode is looked up only if a class or id differs from the
    // selector's in ASCII case alone, which is rare, instead of walking to the document on every call.
    private MatchContext? NewLazyContext() =>
        !_usesClassOrId ? NewContext(false)
        : _cachePositions ? new MatchContext { Mode = QuirksMode.Unknown } : MatchContext.UnknownOnly;

    private enum QuirksMode : byte { NoQuirks, Quirks, Unknown }

    // True if `element`'s document is in quirks mode, as far as matching needs to know.
    private static bool IsQuirks(Element element, MatchContext? context) => context?.Mode switch
    {
        QuirksMode.Quirks => true,
        QuirksMode.Unknown => element.OwnerDocument is { IsQuirksMode: true },
        _ => false,
    };

    private static bool UsesSiblingPositions(Selector[] roots)
    {
        foreach (var root in roots)
        {
            for (Selector? branch = root; branch is not null; branch = branch.Next)
            {
                foreach (var pc in branch.Compound.PseudoClasses)
                {
                    if (pc.Type is PseudoClassType.NthOfType or PseudoClassType.NthLastOfType ||
                        ((pc.Type is PseudoClassType.NthChild or PseudoClassType.NthLastChild) && pc.InnerSelectors is null))
                        return true;
                    if (pc.InnerSelectors is { } children && UsesSiblingPositions(children)) return true;
                }
            }
        }
        return false;
    }

    /// <summary>Returns every matching element in document order.</summary>
    public ImmutableArray<Element> QuerySelectorAll(Document document, DocumentIndex? index = null)
    {
        var results = ImmutableArray.CreateBuilder<Element>();
        Collect(document.DocumentElement, index, exclude: null, results, firstOnly: false);
        return results.DrainToImmutable();
    }

    /// <summary>Returns the first matching element in document order, stopping as soon as it is found.</summary>
    public Element? QuerySelector(Document document, DocumentIndex? index = null) =>
        Collect(document.DocumentElement, index, exclude: null, results: null, firstOnly: true);

    // DOM semantics for Element.querySelector(All): descendants only, never the element itself.
    internal ImmutableArray<Element> QueryDescendants(Element scope)
    {
        var results = ImmutableArray.CreateBuilder<Element>();
        Collect(scope, null, exclude: scope, results, firstOnly: false);
        return results.DrainToImmutable();
    }

    internal Element? QueryFirstDescendant(Element scope) =>
        Collect(scope, null, exclude: scope, results: null, firstOnly: true);

    /// <summary>True if <paramref name="element"/> matches any branch of the selector list.</summary>
    public bool Matches(Element element) => MatchesAny(element, scope: null, NewLazyContext());

    // For matchers that know the mode themselves (the streaming query builds elements outside a document).
    internal bool Matches(Element element, bool quirks) => MatchesAny(element, scope: null, NewContext(quirks && _usesClassOrId));

    private Element? Collect(Element? root, DocumentIndex? index, Element? exclude, ImmutableArray<Element>.Builder? results, bool firstOnly)
    {
        if (root is null || _roots.Length == 0) return null;
        if (index is not null && !ReferenceEquals(index.IndexedDocument, root.OwnerDocument))
            index = null;

        // The cursor belongs to this query, not to the globally reusable CompiledSelector.
        MatchContext? context = NewContext(InQuirksDocument(root));
        if (index is null) return WalkAll(root, exclude, results, firstOnly, context);

        if (_roots.Length == 1)
        {
            // Nothing to narrow by (no id, class or tag): the plain walk is cheaper than enumerating the index.
            if (!HasIndexKey(_roots[0], index)) return WalkAll(index.DocumentElement ?? root, exclude, results, firstOnly, context);
            foreach (var element in GetCandidates(_roots[0], index))
            {
                if (ReferenceEquals(element, exclude) || !MatchesInternal(element, _roots[0], scope: null, context: context)) continue;
                if (firstOnly) return element;
                results!.Add(element);
            }
            return null;
        }

        // Several branches can match the same element, and the union must be in document order
        // whatever the branch order. Gathering candidates through the index only pays off when the
        // branches are selective; if together they touch more than a quarter of the elements, or a
        // branch has nothing to narrow by, a single document-order walk is cheaper.
        long candidates = 0;
        foreach (var branch in _roots)
        {
            if (!HasIndexKey(branch, index)) return WalkAll(index.DocumentElement ?? root, exclude, results, firstOnly, context);
            candidates += EstimateCandidates(branch, index);
        }
        if (candidates > index.ElementCount / 4) return WalkAll(index.DocumentElement ?? root, exclude, results, firstOnly, context);

        // Each branch's candidates come from the index in document order, so its matches do too:
        // the first match of each branch is enough for QuerySelector, and the union is a sort of
        // (rank, element) pairs on the integer rank with duplicates (same rank) dropped.
        var ranks = index.Ranks;
        if (firstOnly)
        {
            Element? best = null;
            int bestRank = int.MaxValue;
            foreach (var branch in _roots)
            {
                foreach (var element in GetCandidates(branch, index))
                {
                    if (ReferenceEquals(element, exclude) || !MatchesInternal(element, branch, scope: null, context: context)) continue;
                    int rank = ranks.TryGetValue(element, out int r) ? r : int.MaxValue;
                    if (rank < bestRank) { bestRank = rank; best = element; }
                    break;
                }
            }
            return best;
        }

        // At most `candidates` matches: one pair of arrays, sorted in place on the integer ranks.
        var keys = new int[candidates];
        var found = new Element[candidates];
        int count = 0;
        foreach (var branch in _roots)
        {
            foreach (var element in GetCandidates(branch, index))
            {
                if (ReferenceEquals(element, exclude) || !MatchesInternal(element, branch, scope: null, context: context)) continue;
                keys[count] = ranks.TryGetValue(element, out int r) ? r : int.MaxValue;
                found[count++] = element;
            }
        }
        if (count == 0) return null;

        Array.Sort(keys, found, 0, count);
        results!.Add(found[0]);
        for (int i = 1; i < count; i++)
        {
            if (ReferenceEquals(found[i], found[i - 1])) continue;
            // Equal ranks are the same element; an unranked element (int.MaxValue) cannot occur in an
            // up-to-date index, but keep each distinct one if it does.
            if (keys[i] == keys[i - 1] && keys[i] != int.MaxValue) continue;
            results.Add(found[i]);
        }
        return null;
    }

    private static bool HasIndexKey(Selector branch, DocumentIndex index)
    {
        var c = branch.Compound;
        return UsesIdKey(c, index) || c.Classes.Length > 0 || (!string.IsNullOrEmpty(c.TagName) && c.TagName != "*");
    }

    private static bool UsesIdKey(CompoundSelector c, DocumentIndex index) =>
        !string.IsNullOrEmpty(c.Id) && index.IdLookupIsExactForSelectors;

    // One document-order walk testing every branch: no candidate lists, no de-dupe set, and no
    // traversal stack (it follows parent/sibling links), so wide documents cost nothing extra.
    private Element? WalkAll(Element root, Element? exclude, ImmutableArray<Element>.Builder? results, bool firstOnly, MatchContext? context)
    {
        Element? node = root;
        while (node != null)
        {
            if (!ReferenceEquals(node, exclude) && MatchesAny(node, exclude, context))
            {
                if (firstOnly) return node;
                results!.Add(node);
            }

            var next = !ReferenceEquals(node, root) && node.IsTemplate ? null : FirstElementChild(node);
            while (next == null && node != null && !ReferenceEquals(node, root))
            {
                next = NextElementSibling(node);
                if (next == null) node = node.Parent as Element;
            }
            node = next;
        }
        return null;
    }

    private static Element? FirstElementChild(Element element)
    {
        for (var c = element.FirstChild; c != null; c = c.NextSibling)
            if (c is Element e) return e;
        return null;
    }

    private static Element? NextElementSibling(Element element)
    {
        for (var c = element.NextSibling; c != null; c = c.NextSibling)
            if (c is Element e) return e;
        return null;
    }

    private static ImmutableArray<Element> RarestClassCandidates(string[] classes, DocumentIndex index)
    {
        var best = index.GetClassCandidates(classes[0]);
        for (int i = 1; i < classes.Length && best.Length > 0; i++)
        {
            var next = index.GetClassCandidates(classes[i]);
            if (next.Length < best.Length) best = next;
        }
        return best;
    }

    private static int EstimateCandidates(Selector root, DocumentIndex index)
    {
        var c = root.Compound;
        if (UsesIdKey(c, index)) return index.GetAllById(c.Id).Length;
        if (c.Classes.Length > 0) return RarestClassCandidates(c.Classes, index).Length;
        if (!string.IsNullOrEmpty(c.TagName) && c.TagName != "*") return index.GetTagCandidates(c.TagName).Length;
        return index.ElementCount;
    }

    private static IEnumerable<Element> GetCandidates(Selector root, DocumentIndex index)
    {
        var c = root.Compound;
        if (UsesIdKey(c, index)) return index.GetAllById(c.Id);
        if (c.Classes.Length > 0) return RarestClassCandidates(c.Classes, index);
        if (!string.IsNullOrEmpty(c.TagName) && c.TagName != "*") return index.GetTagCandidates(c.TagName);

        return index.DocumentElement is { } documentElement ? Descendants(documentElement) : [];
    }

    private static IEnumerable<Element> Descendants(Element root)
    {
        var pending = new Stack<Element>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var element = pending.Pop();
            yield return element;
            PushChildrenInReverse(element, pending);
        }
    }

    private static void PushChildrenInReverse(Element element, Stack<Element> pending)
    {
        if (element.IsTemplate) return; // template content is inert
        for (var child = element.LastChild; child != null; child = child.PreviousSibling)
        {
            if (child is Element childElement) pending.Push(childElement);
        }
    }

    internal bool MatchesScoped(Element element, Element scope) => MatchesAny(element, scope, NewLazyContext());

    // Element.Closest: the mode is looked up once for the whole walk up the ancestors.
    internal Element? Closest(Element element)
    {
        var context = NewContext(InQuirksDocument(element));
        for (Element? e = element; e != null; e = e.Parent as Element)
            if (MatchesAny(e, element, context)) return e;
        return null;
    }

    // A matcher that tests many elements of one tree: build the context once and pass it to every call.
    internal object? CreateMatchState(Node node) => NewContext(InQuirksDocument(node));

    internal object? CreateMatchState(bool quirks) => NewContext(quirks);

    internal bool MatchesWithScope(Element element, Element? scope, object? state) => MatchesAny(element, scope, (MatchContext?)state);

    // Element queries bind :scope to the element they run on (exclude is that element); document
    // queries leave it null, where :scope means the root element.
    private bool MatchesAny(Element element, Element? scope, MatchContext? context = null)
    {
        var roots = _roots;
        var tags = _subjectTags;
        string tagName = element.TagName;
        for (int i = 0; i < roots.Length; i++)
        {
            if (tags[i] is { } tag && !SameTag(tagName, tag)) continue;
            if (MatchesInternal(element, roots[i], scope, skipTagCheck: true, context: context)) return true;
        }
        return false;
    }

    // Tag names compare ASCII case-insensitively (foreign elements keep their camelCase); the length
    // check rejects most pairs before any character is compared.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    private static bool SameTag(string a, string b) =>
        a.Length == b.Length && (ReferenceEquals(a, b) || string.Equals(a, b, StringComparison.OrdinalIgnoreCase));

    private static bool MatchesInternal(Element element, Selector selector, Element? scope, bool skipTagCheck = false, MatchContext? context = null)
    {
        if (!MatchesCompound(element, selector.Compound, scope, skipTagCheck, context)) return false;

        if (selector.Next == null) return true;

        return selector.Combinator switch
        {
            Combinator.Descendant => MatchDescendant(element, selector.Next, scope, context),
            Combinator.Child => element.Parent is Element p && MatchesInternal(p, selector.Next, scope, context: context),
            Combinator.NextSibling => MatchNextSibling(element, selector.Next, scope, context),
            Combinator.SubsequentSibling => MatchSubsequentSibling(element, selector.Next, scope, context),
            _ => false
        };
    }

    private static bool MatchDescendant(Element element, Selector next, Element? scope, MatchContext? context)
    {
        var parent = element.Parent as Element;
        while (parent != null)
        {
            if (MatchesInternal(parent, next, scope, context: context)) return true;
            parent = parent.Parent as Element;
        }
        return false;
    }

    private static bool MatchNextSibling(Element element, Selector next, Element? scope, MatchContext? context)
    {
        for (var sib = element.PreviousSibling; sib != null; sib = sib.PreviousSibling)
        {
            if (sib is Element e) return MatchesInternal(e, next, scope, context: context);
        }
        return false;
    }

    private static bool MatchSubsequentSibling(Element element, Selector next, Element? scope, MatchContext? context)
    {
        for (var sib = element.PreviousSibling; sib != null; sib = sib.PreviousSibling)
        {
            if (sib is Element e && MatchesInternal(e, next, scope, context: context)) return true;
        }
        return false;
    }

    private static bool MatchesCompound(Element element, CompoundSelector compound, Element? scope, bool skipTagCheck, MatchContext? context)
    {
        if (!skipTagCheck && !string.IsNullOrEmpty(compound.TagName) && compound.TagName != "*" && !SameTag(element.TagName, compound.TagName))
            return false;

        var attributes = element.ReadAttributes;

        // An exact match settles a class or id; a match in ASCII case alone needs quirks mode.
        if (!string.IsNullOrEmpty(compound.Id) &&
            !(attributes.TryGetSpan("id", out var id) &&
              (id.SequenceEqual(compound.Id) || (HtmlUtils.AttributeValueEquals(id, compound.Id, true) && IsQuirks(element, context)))))
            return false;

        if (compound.Classes.Length > 0)
        {
            if (!attributes.TryGetSpan("class", out var elementClass) || elementClass.IsEmpty) return false;
            foreach (var cls in compound.Classes)
            {
                if (!HtmlUtils.ClassListContains(elementClass, cls, StringComparison.Ordinal) &&
                    !(HtmlUtils.AttributeWordContains(elementClass, cls, true) && IsQuirks(element, context)))
                    return false;
            }
        }

        foreach (var attr in compound.Attributes)
        {
            if (!attributes.TryGetSpan(attr.Name, out var val)) return false;
            if (attr.Operator == AttributeOperator.Exists) continue;

            if (attr.IdSelector) // a second #id in the compound
            {
                if (!val.SequenceEqual(attr.Value) && !(HtmlUtils.AttributeValueEquals(val, attr.Value, true) && IsQuirks(element, context)))
                    return false;
                continue;
            }
            bool asciiIgnoreCase = attr.CaseInsensitive || (attr.HtmlCaseInsensitive && element.Namespace == ElementNamespace.Html);
            ReadOnlySpan<char> expected = attr.Value;
            switch (attr.Operator)
            {
                case AttributeOperator.Equals:
                    if (!HtmlUtils.AttributeValueEquals(val, expected, asciiIgnoreCase)) return false;
                    break;
                case AttributeOperator.NotEquals:
                    if (HtmlUtils.AttributeValueEquals(val, expected, asciiIgnoreCase)) return false;
                    break;
                case AttributeOperator.StartsWith:
                    if (expected.IsEmpty || !HtmlUtils.AttributeValueStartsWith(val, expected, asciiIgnoreCase)) return false;
                    break;
                case AttributeOperator.EndsWith:
                    if (expected.IsEmpty || !HtmlUtils.AttributeValueEndsWith(val, expected, asciiIgnoreCase)) return false;
                    break;
                case AttributeOperator.Includes:
                    if (!HtmlUtils.AttributeWordContains(val, expected, asciiIgnoreCase)) return false;
                    break;
                case AttributeOperator.Substring:
                    if (expected.IsEmpty || !HtmlUtils.AttributeValueContains(val, expected, asciiIgnoreCase)) return false;
                    break;
                case AttributeOperator.DashMatch:
                    if (!HtmlUtils.AttributeValueEquals(val, expected, asciiIgnoreCase) &&
                        !(val.Length > expected.Length && val[expected.Length] == '-' && HtmlUtils.AttributeValueStartsWith(val, expected, asciiIgnoreCase)))
                        return false;
                    break;
            }
        }

        foreach (var pc in compound.PseudoClasses)
        {
            switch (pc.Type)
            {
                case PseudoClassType.FirstChild:
                    if (HasElementSibling(element.PreviousSibling, forward: false)) return false;
                    break;

                case PseudoClassType.LastChild:
                    if (HasElementSibling(element.NextSibling, forward: true)) return false;
                    break;

                case PseudoClassType.OnlyChild:
                    if (HasElementSibling(element.PreviousSibling, forward: false) ||
                        HasElementSibling(element.NextSibling, forward: true)) return false;
                    break;

                case PseudoClassType.NthChild:
                    if (pc.InnerSelectors is { } ofChild)
                    {
                        if (!MatchesList(element, ofChild, scope, context) ||
                            !MatchesNthFormula(GetFilteredIndex(element, ofChild, scope, fromEnd: false, context), pc.NthA, pc.NthB)) return false;
                    }
                    else if (!MatchesNthFormula(context?.GetPosition(element, null, fromEnd: false) ?? GetElementIndex(element), pc.NthA, pc.NthB)) return false;
                    break;

                case PseudoClassType.FirstOfType:
                    if (!IsFirstOfType(element)) return false;
                    break;

                case PseudoClassType.LastOfType:
                    if (!IsLastOfType(element)) return false;
                    break;

                case PseudoClassType.OnlyOfType:
                    if (!IsFirstOfType(element) || !IsLastOfType(element)) return false;
                    break;

                case PseudoClassType.NthOfType:
                    if (!MatchesNthFormula(context?.GetPosition(element, element.TagName, fromEnd: false) ?? GetElementIndexOfType(element), pc.NthA, pc.NthB)) return false;
                    break;

                case PseudoClassType.NthLastChild:
                    if (pc.InnerSelectors is { } ofLast)
                    {
                        if (!MatchesList(element, ofLast, scope, context) ||
                            !MatchesNthFormula(GetFilteredIndex(element, ofLast, scope, fromEnd: true, context), pc.NthA, pc.NthB)) return false;
                    }
                    else if (!MatchesNthFormula(context?.GetPosition(element, null, fromEnd: true) ?? GetElementIndexFromEnd(element), pc.NthA, pc.NthB)) return false;
                    break;

                case PseudoClassType.NthLastOfType:
                    if (!MatchesNthFormula(context?.GetPosition(element, element.TagName, fromEnd: true) ?? GetElementIndexOfTypeFromEnd(element), pc.NthA, pc.NthB)) return false;
                    break;

                case PseudoClassType.Empty:
                    // No element children and no non-empty text (comments are ignored).
                    for (var child = element.FirstChild; child != null; child = child.NextSibling)
                        if (child is Element || child is Text { Data.Length: > 0 }) return false;
                    break;

                case PseudoClassType.Root:
                    if (element.Parent is not Document) return false;
                    break;

                case PseudoClassType.Not:
                    if (pc.InnerSelectors is { } inner && MatchesList(element, inner, scope, context)) return false;
                    break;

                case PseudoClassType.Is:
                case PseudoClassType.Where:
                    if (pc.InnerSelectors is not { } any || !MatchesList(element, any, scope, context)) return false;
                    break;

                case PseudoClassType.Has:
                    if (pc.InnerSelectors is not { Length: > 0 } relative || !HasRelative(element, relative, context)) return false;
                    break;

                case PseudoClassType.Scope:
                    if (scope is null ? element.Parent is not Document : !ReferenceEquals(element, scope)) return false;
                    break;

                case PseudoClassType.Checked:
                    if (!FormState.IsChecked(element)) return false;
                    break;

                case PseudoClassType.Disabled:
                    if (!FormState.CanBeDisabled(element) || !FormState.IsDisabled(element)) return false;
                    break;

                case PseudoClassType.Enabled:
                    if (!FormState.CanBeDisabled(element) || FormState.IsDisabled(element)) return false;
                    break;

                case PseudoClassType.Required:
                    if (!FormState.IsRequirable(element) || !attributes.Contains("required")) return false;
                    break;

                case PseudoClassType.Optional:
                    if (!FormState.IsRequirable(element) || attributes.Contains("required")) return false;
                    break;

                case PseudoClassType.AnyLink:
                    if (element.Namespace != ElementNamespace.Html || element.TagName is not ("a" or "area") || !attributes.Contains("href")) return false;
                    break;

                case PseudoClassType.ReadWrite:
                    if (!FormState.IsReadWrite(element)) return false;
                    break;

                case PseudoClassType.ReadOnly:
                    if (FormState.IsReadWrite(element)) return false;
                    break;

                case PseudoClassType.PlaceholderShown:
                    if (!FormState.IsPlaceholderShown(element)) return false;
                    break;

                case PseudoClassType.Contains:
                    if (pc.Argument.Length > 0 && !ContainsText(element, pc.Argument)) return false;
                    break;

                case PseudoClassType.Lang:
                    if (!ElementState.MatchesLang(element, pc.Argument)) return false;
                    break;

                case PseudoClassType.Dir:
                    if (!ElementState.IsDirection(element, rtl: pc.Argument == "rtl")) return false;
                    break;

                case PseudoClassType.Default:
                    if (!FormState.IsDefault(element)) return false;
                    break;

                case PseudoClassType.InRange:
                    if (FormState.RangeState(element) != FormState.Range.In) return false;
                    break;

                case PseudoClassType.OutOfRange:
                    if (FormState.RangeState(element) != FormState.Range.Out) return false;
                    break;

                case PseudoClassType.Open:
                    if (!(element.Namespace == ElementNamespace.Html && element.TagName is "details" or "dialog" && element.ReadAttributes.Contains("open"))) return false;
                    break;

                case PseudoClassType.Heading:
                    if (!ElementState.IsHeading(element, pc.Argument)) return false;
                    break;

                case PseudoClassType.Defined:
                    if (element.Namespace == ElementNamespace.Html && element.TagName.Contains('-')) return false;
                    break;

                default:
                    // Pseudo-classes this engine does not implement (:hover, :checked, ...) match
                    // nothing rather than silently matching everything.
                    return false;
            }
        }

        return true;
    }

    private static bool MatchesList(Element element, Selector[] list, Element? scope, MatchContext? context)
    {
        foreach (var branch in list)
            if (MatchesInternal(element, branch, scope, context: context)) return true;
        return false;
    }

    // :has(): each branch is ":scope <combinator> ...", so a candidate must match it with :scope
    // bound to `element`. Descendant/child branches can only be satisfied inside the element;
    // sibling branches by a later sibling or something inside one.
    private static bool HasRelative(Element element, Selector[] branches, MatchContext? context)
    {
        // A branch with one step after :scope (":scope > a", ":scope + a", ":scope ~ a") can only match
        // a child or a following sibling itself, so it is checked there without walking any subtree.
        // Longer branches (and plain descendants) share one walk of the subtree and of the siblings.
        bool anyShort = false, anyDeep = false;
        foreach (var branch in branches)
        {
            if (!IsOneStep(branch))
            {
                anyDeep = true;
                continue;
            }
            anyShort = true;
            switch (branch.Combinator)
            {
                case Combinator.Child:
                    if (element.IsTemplate) break;
                    for (var child = element.FirstChild; child != null; child = child.NextSibling)
                        if (child is Element c && MatchesInternal(c, branch, element, context: context)) return true;
                    break;
                case Combinator.NextSibling:
                    if (NextElementSibling(element) is { } next && MatchesInternal(next, branch, element, context: context)) return true;
                    break;
                default:
                    for (var sib = element.NextSibling; sib != null; sib = sib.NextSibling)
                        if (sib is Element e && MatchesInternal(e, branch, element, context: context)) return true;
                    break;
            }
        }
        if (!anyDeep) return false;
        // Mixed lists are rare; only they pay for a filtered copy.
        var deep = anyShort ? Array.FindAll(branches, branch => !IsOneStep(branch)) : branches;

        bool needDescendants = false, needAllSiblings = false, needNextSiblingOnly = false;
        foreach (var branch in deep)
        {
            // The chain is stored right-to-left, so the combinator next to :scope is on the link
            // whose Next is the :scope compound.
            var link = branch;
            bool hasLaterSiblingComb = false;
            while (link.Next is { Next: not null } next)
            {
                if (link.Combinator is Combinator.NextSibling or Combinator.SubsequentSibling)
                    hasLaterSiblingComb = true;
                link = next;
            }
            if (link.Combinator == Combinator.SubsequentSibling) needAllSiblings = true;
            else if (link.Combinator == Combinator.NextSibling)
            {
                if (hasLaterSiblingComb) needAllSiblings = true;
                else needNextSiblingOnly = true;
            }
            else needDescendants = true;
        }

        if (needDescendants && element.FirstChild is not null && !element.IsTemplate && SearchSubtree(element, element, deep, includeRoot: false, context))
            return true;

        if (needAllSiblings)
        {
            for (var sib = element.NextSibling; sib != null; sib = sib.NextSibling)
            {
                if (sib is Element e && SearchSubtree(e, element, deep, includeRoot: true, context)) return true;
            }
        }
        else if (needNextSiblingOnly)
        {
            if (NextElementSibling(element) is { } nextSib && SearchSubtree(nextSib, element, deep, includeRoot: true, context))
                return true;
        }
        return false;
    }

    private static bool IsOneStep(Selector branch) =>
        branch.Next is { Next: null } && branch.Combinator is Combinator.Child or Combinator.NextSibling or Combinator.SubsequentSibling;

    // Iterative pre-order walk of root's subtree (template content is inert).
    private static bool SearchSubtree(Element root, Element scope, Selector[] branches, bool includeRoot, MatchContext? context)
    {
        Element? node = includeRoot ? root : FirstElementChild(root);
        if (node is null) return false;
        while (node != null)
        {
            if (MatchesList(node, branches, scope, context)) return true;

            var next = node.IsTemplate ? null : FirstElementChild(node);
            while (next == null && node != null && !ReferenceEquals(node, root))
            {
                next = NextElementSibling(node);
                if (next == null)
                {
                    node = node.Parent as Element;
                    if (ReferenceEquals(node, root)) node = null;
                }
            }
            node = next;
        }
        return false;
    }

    private sealed class MatchContext
    {
        // Whether the document is in quirks mode, where class and id selectors compare ASCII
        // case-insensitively, or Unknown when it is looked up only if a comparison needs it.
        public QuirksMode Mode { get; init; }

        // Shared by queries that use no sibling positions: GetPosition is never called on them.
        public static readonly MatchContext QuirksOnly = new() { Mode = QuirksMode.Quirks };
        public static readonly MatchContext UnknownOnly = new() { Mode = QuirksMode.Unknown };

        private const int MaxSavedCursors = 256;
        private Node? _parent;
        private string? _tag;
        private SiblingCursor _cursor;
        private Dictionary<(Node Parent, string? Tag), SiblingCursor>? _saved;

        // Sibling lists up to this many nodes are counted directly: a typical row or list is short,
        // and a direct count is cheaper there than switching and saving cursors.
        private const int DirectCountLimit = 32;

        public int GetPosition(Element element, string? tag, bool fromEnd)
        {
            if (element.Parent is not { } parent || parent.FirstChild == parent.LastChild)
                return 1;

            if (!ReferenceEquals(parent, _parent) || !string.Equals(tag, _tag, StringComparison.Ordinal))
            {
                int position = 1, steps = 0;
                for (var sibling = fromEnd ? element.NextSibling : element.PreviousSibling;
                     sibling is not null;
                     sibling = fromEnd ? sibling.NextSibling : sibling.PreviousSibling)
                {
                    if (++steps > DirectCountLimit) { position = 0; break; }
                    if (SiblingCursor.Counts(sibling, tag)) position++;
                }
                if (position > 0) return position;

                if (_parent is not null)
                {
                    _saved ??= new();
                    if (_saved.Count >= MaxSavedCursors) _saved.Clear();
                    _saved[(_parent, _tag)] = _cursor;
                }
                _parent = parent;
                _tag = tag;
                _cursor = _saved is not null && _saved.TryGetValue((parent, tag), out var saved)
                    ? saved : default;
            }

            return _cursor.GetPosition(element, tag, fromEnd);
        }
    }

    private struct SiblingCursor
    {
        private Element? _previous;
        private int _position;
        private int _total; // 0 until a reverse ordinal is requested

        public int GetPosition(Element element, string? tag, bool fromEnd)
        {
            if (_previous is null)
            {
                _position = 1;
                for (var sibling = element.PreviousSibling; sibling is not null; sibling = sibling.PreviousSibling)
                    if (Counts(sibling, tag)) _position++;
            }
            else if (!ReferenceEquals(_previous, element))
            {
                // Match order is usually forward, but combinators and nested :has/:is matches can
                // visit an earlier sibling too. Search in both directions, counting only elements
                // (or elements of the requested tag), since either direction can be the short one.
                var before = _previous.PreviousSibling;
                var after = _previous.NextSibling;
                int reverse = _position, forward = _position;
                while (before is not null || after is not null)
                {
                    if (after is not null)
                    {
                        if (Counts(after, tag)) forward++;
                        if (ReferenceEquals(after, element)) { _position = forward; break; }
                        after = after.NextSibling;
                    }
                    if (before is not null)
                    {
                        if (Counts(before, tag)) reverse--;
                        if (ReferenceEquals(before, element)) { _position = reverse; break; }
                        before = before.PreviousSibling;
                    }
                }
            }
            _previous = element;

            if (!fromEnd) return _position;
            if (_total == 0)
            {
                _total = _position;
                for (var sibling = element.NextSibling; sibling is not null; sibling = sibling.NextSibling)
                    if (Counts(sibling, tag)) _total++;
            }
            return _total - _position + 1;
        }

        internal static bool Counts(Node node, string? tag) =>
            node is Element e && (tag is null || SameTag(e.TagName, tag));
    }

    // 1-based position of element among its siblings that match `filter` (for :nth-child(An+B of S)).
    private static int GetFilteredIndex(Element element, Selector[] filter, Element? scope, bool fromEnd, MatchContext? context)
    {
        int index = 1;
        for (var sib = fromEnd ? element.NextSibling : element.PreviousSibling; sib != null; sib = fromEnd ? sib.NextSibling : sib.PreviousSibling)
        {
            if (sib is Element e && MatchesList(e, filter, scope, context)) index++;
        }
        return index;
    }

    private static bool HasElementSibling(Node? start, bool forward)
    {
        for (var sib = start; sib != null; sib = forward ? sib.NextSibling : sib.PreviousSibling)
            if (sib is Element) return true;
        return false;
    }

    private static bool IsFirstOfType(Element element)
    {
        for (var pre = element.PreviousSibling; pre != null; pre = pre.PreviousSibling)
        {
            if (pre is Element pe && string.Equals(pe.TagName, element.TagName, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static bool IsLastOfType(Element element)
    {
        for (var next = element.NextSibling; next != null; next = next.NextSibling)
        {
            if (next is Element ne && string.Equals(ne.TagName, element.TagName, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    private static int GetElementIndexOfType(Element element)
    {
        int index = 1;
        for (var pre = element.PreviousSibling; pre != null; pre = pre.PreviousSibling)
        {
            if (pre is Element pe && string.Equals(pe.TagName, element.TagName, StringComparison.OrdinalIgnoreCase)) index++;
        }
        return index;
    }

    private static int GetElementIndexFromEnd(Element element)
    {
        int index = 1;
        for (var next = element.NextSibling; next != null; next = next.NextSibling)
        {
            if (next is Element) index++;
        }
        return index;
    }

    private static int GetElementIndexOfTypeFromEnd(Element element)
    {
        int index = 1;
        for (var next = element.NextSibling; next != null; next = next.NextSibling)
        {
            if (next is Element ne && string.Equals(ne.TagName, element.TagName, StringComparison.OrdinalIgnoreCase)) index++;
        }
        return index;
    }

    // Evaluates the CSS An+B formula: element at 1-based `index` matches if there exists an
    // integer k >= 0 with index == A*k + B (A == 0 degenerates to "index == B").
    private static bool MatchesNthFormula(int index, int a, int b)
    {
        if (a == 0) return index == b;

        long diff = (long)index - b;
        if (diff % a != 0) return false;
        return diff / a >= 0;
    }

    // Iterative substring search across an element's text (matching TextContent semantics, skipping
    // template content) without allocating a combined string for single-text-node elements or direct hits.
    private static bool ContainsText(Element element, string needle)
    {
        var first = element.FirstChild;
        if (first is null) return false;
        if (first is Text only && first.NextSibling is null)
            return only.Data.Contains(needle, StringComparison.Ordinal);

        string? firstNonEmpty = null;
        System.Text.StringBuilder? sb = null;
        Node? node = first;
        while (node is not null)
        {
            if (node is Text { Data.Length: > 0 } text)
            {
                if (text.Data.Contains(needle, StringComparison.Ordinal)) return true;
                if (firstNonEmpty is null)
                {
                    firstNonEmpty = text.Data;
                }
                else
                {
                    sb ??= new System.Text.StringBuilder(firstNonEmpty);
                    sb.Append(text.Data);
                }
            }
            else if (node is Element { IsTemplate: false } && node.FirstChild is { } child)
            {
                node = child;
                continue;
            }

            while (node.NextSibling is null)
            {
                node = node.Parent!;
                if (ReferenceEquals(node, element))
                    return sb is not null && sb.ToString().Contains(needle, StringComparison.Ordinal);
            }
            node = node.NextSibling;
        }
        return sb is not null && sb.ToString().Contains(needle, StringComparison.Ordinal);
    }

    private static int GetElementIndex(Element element)
    {
        int index = 1;
        for (var pre = element.PreviousSibling; pre != null; pre = pre.PreviousSibling)
        {
            if (pre is Element) index++;
        }
        return index;
    }
}