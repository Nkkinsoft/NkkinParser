using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using NkkinParser.Indexing;
using NkkinParser.Selectors;

namespace NkkinParser;

/// <summary>CSS-selector queries over a parsed document. Selector text is compiled once and cached process-wide.</summary>
public static class DocumentExtensions
{
    private static readonly SelectorCache _cache = new SelectorCache(512);

    internal static CompiledSelector Compile(string selector) => _cache.GetOrAdd(selector);

    /// <summary>Returns the first element matching <paramref name="selector"/>, or <see langword="null"/>. Stops at the first match.</summary>
    public static Element? QuerySelector(this Document doc, string selector, DocumentIndex? index = null) =>
        _cache.GetOrAdd(selector).QuerySelector(doc, index);

    /// <summary>Returns all elements matching <paramref name="selector"/>, in document order.</summary>
    public static ImmutableArray<Element> QuerySelectorAll(this Document doc, string selector, DocumentIndex? index = null) =>
        _cache.GetOrAdd(selector).QuerySelectorAll(doc, index);

    /// <summary>Asynchronous view over <see cref="QuerySelectorAll(Document, string, DocumentIndex?)"/>.</summary>
    public static async IAsyncEnumerable<Element> QuerySelectorAllAsync(
        this Document doc,
        string selector,
        DocumentIndex? index = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var results = _cache.GetOrAdd(selector).QuerySelectorAll(doc, index);

        int yielded = 0;
        foreach (var e in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return e;

            // Hand the thread back now and then; yielding per element costs far more than the match.
            if ((++yielded & 1023) == 0) await Task.Yield();
        }
    }

    /// <summary>Returns the first element matching <paramref name="selector"/>, or <see langword="null"/>. Stops at the first match.</summary>
    public static Element? QuerySelector(this Document doc, CompiledSelector selector, DocumentIndex? index = null)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return selector.QuerySelector(doc, index);
    }

    /// <summary>Returns all elements matching <paramref name="selector"/>, in document order.</summary>
    public static ImmutableArray<Element> QuerySelectorAll(this Document doc, CompiledSelector selector, DocumentIndex? index = null)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return selector.QuerySelectorAll(doc, index);
    }

    /// <summary>Returns the first descendant of <paramref name="element"/> matching <paramref name="selector"/> (never the element itself).</summary>
    public static Element? QuerySelector(this Element element, string selector) =>
        _cache.GetOrAdd(selector).QueryFirstDescendant(element);

    /// <summary>Returns all descendants of <paramref name="element"/> matching <paramref name="selector"/> (never the element itself).</summary>
    public static ImmutableArray<Element> QuerySelectorAll(this Element element, string selector) =>
        _cache.GetOrAdd(selector).QueryDescendants(element);

    /// <summary>Returns the first descendant of <paramref name="element"/> matching <paramref name="selector"/> (never the element itself).</summary>
    public static Element? QuerySelector(this Element element, CompiledSelector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return selector.QueryFirstDescendant(element);
    }

    /// <summary>Returns all descendants of <paramref name="element"/> matching <paramref name="selector"/> (never the element itself).</summary>
    public static ImmutableArray<Element> QuerySelectorAll(this Element element, CompiledSelector selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        return selector.QueryDescendants(element);
    }

    /// <summary>True if <paramref name="element"/> matches <paramref name="selector"/> (inside it, <c>:scope</c> is this element).</summary>
    public static bool Matches(this Element element, CompiledSelector selector)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(selector);
        return selector.MatchesScoped(element, element);
    }

    /// <summary>Returns <paramref name="element"/> or its nearest ancestor matching <paramref name="selector"/>, or <see langword="null"/>.</summary>
    public static Element? Closest(this Element element, CompiledSelector selector)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(selector);
        for (Element? e = element; e != null; e = e.Parent as Element)
            if (selector.MatchesScoped(e, element)) return e;
        return null;
    }
}