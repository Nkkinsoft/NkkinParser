using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;

namespace NkkinParser.Indexing;

/// <summary>
/// Precomputed id/class/tag lookups for one document, built by a single walk. Build one per
/// document and reuse it across repeated queries. Class and tag lookups are case-insensitive,
/// matching how the selector engine compares them, so results never depend on whether an index
/// was supplied.
/// </summary>
public sealed class DocumentIndex
{
    private readonly Document _document;
    private readonly FrozenDictionary<string, ImmutableArray<Element>> _ids;
    private readonly FrozenDictionary<string, ImmutableArray<Element>> _classes;
    private readonly FrozenDictionary<string, ImmutableArray<Element>> _tags;
    private readonly Dictionary<Element, int> _ranks;

    internal int ElementCount { get; private set; }
    internal Document IndexedDocument => _document;

    /// <summary>The root element that was indexed.</summary>
    public Element? DocumentElement => _document.DocumentElement;

    /// <summary>Indexes <paramref name="document"/>. The arena parameter is unused and kept for API compatibility.</summary>
    public DocumentIndex(Document document, ArenaAllocator? arena = null)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));

        var idsBuilder = new Dictionary<string, ImmutableArray<Element>.Builder>(StringComparer.Ordinal);
        var classesBuilder = new Dictionary<string, ImmutableArray<Element>.Builder>(StringComparer.OrdinalIgnoreCase);
        var tagsBuilder = new Dictionary<string, ImmutableArray<Element>.Builder>(StringComparer.OrdinalIgnoreCase);
        var ranks = new Dictionary<Element, int>();

        Index(document.DocumentElement, idsBuilder, classesBuilder, tagsBuilder, ranks);

        _ranks = ranks;
        _ids = idsBuilder.ToFrozenDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value.DrainToImmutable(),
            StringComparer.Ordinal);
        _classes = classesBuilder.ToFrozenDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value.DrainToImmutable(),
            StringComparer.OrdinalIgnoreCase);
        _tags = tagsBuilder.ToFrozenDictionary(
            kvp => kvp.Key,
            kvp => kvp.Value.DrainToImmutable(),
            StringComparer.OrdinalIgnoreCase);
    }

    private void Index(
        Element? element,
        Dictionary<string, ImmutableArray<Element>.Builder> idsBuilder,
        Dictionary<string, ImmutableArray<Element>.Builder> classesBuilder,
        Dictionary<string, ImmutableArray<Element>.Builder> tagsBuilder,
        Dictionary<Element, int> ranks)
    {
        if (element is null) return;

        var idLookup = idsBuilder.GetAlternateLookup<ReadOnlySpan<char>>();
        var classLookup = classesBuilder.GetAlternateLookup<ReadOnlySpan<char>>();

        var pending = new Stack<Element>();
        pending.Push(element);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            IndexElement(current, idLookup, classLookup, tagsBuilder, ranks);
            if (current.IsTemplate) continue; // template content is inert

            for (var child = current.LastChild; child is not null; child = child.PreviousSibling)
            {
                if (child is Element childElement) pending.Push(childElement);
            }
        }
    }

    private void IndexElement(
        Element element,
        Dictionary<string, ImmutableArray<Element>.Builder>.AlternateLookup<ReadOnlySpan<char>> idsLookup,
        Dictionary<string, ImmutableArray<Element>.Builder>.AlternateLookup<ReadOnlySpan<char>> classesLookup,
        Dictionary<string, ImmutableArray<Element>.Builder> tagsBuilder,
        Dictionary<Element, int> ranks)
    {
        ranks[element] = ElementCount++;
        var attributes = element.ReadAttributes;

        if (attributes.TryGetSpan("id", out var id) && !id.IsEmpty)
            AddSpan(idsLookup, id, element);

        if (attributes.TryGetSpan("class", out var cls) && !cls.IsEmpty)
        {
            int i = 0;
            while (i < cls.Length)
            {
                while (i < cls.Length && HtmlUtils.IsHtmlSpace(cls[i])) i++;
                int start = i;
                while (i < cls.Length && !HtmlUtils.IsHtmlSpace(cls[i])) i++;
                if (i > start) AddSpan(classesLookup, cls.Slice(start, i - start), element);
            }
        }

        Add(tagsBuilder, element.TagName, element);
    }

    private static void Add(
        Dictionary<string, ImmutableArray<Element>.Builder> map,
        string key,
        Element element)
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = ImmutableArray.CreateBuilder<Element>();
        // A repeated token (class="x x", or "x X" under case-insensitive keys) must not list the
        // element twice: indexed queries would return duplicates. Elements are indexed one at a
        // time, so a duplicate can only be the most recent entry.
        else if (list.Count > 0 && ReferenceEquals(list[^1], element))
            return;
        list.Add(element);
    }

    private static void AddSpan(
        Dictionary<string, ImmutableArray<Element>.Builder>.AlternateLookup<ReadOnlySpan<char>> lookup,
        ReadOnlySpan<char> key,
        Element element)
    {
        if (!lookup.TryGetValue(key, out var list))
            lookup[key] = list = ImmutableArray.CreateBuilder<Element>();
        else if (list.Count > 0 && ReferenceEquals(list[^1], element))
            return;
        list.Add(element);
    }

    internal int GetRank(Element element) => _ranks.TryGetValue(element, out int rank) ? rank : int.MaxValue;

    /// <summary>Gets the first element with the given id (as <c>getElementById</c> does).</summary>
    public bool TryGetById(string id, out Element? element)
    {
        if (_ids.TryGetValue(id, out var list) && list.Length > 0)
        {
            element = list[0];
            return true;
        }
        element = null;
        return false;
    }

    internal ImmutableArray<Element> GetAllById(string id) => Lookup(_ids, id);

    /// <summary>Gets the elements carrying the class, in document order.</summary>
    public ImmutableArray<Element> GetByClass(string cls) => Lookup(_classes, cls);

    /// <summary>Gets the elements with the tag name, in document order.</summary>
    public ImmutableArray<Element> GetByTag(string tag) => Lookup(_tags, tag);

    internal ImmutableArray<Element> GetClassCandidates(string cls) => Lookup(_classes, cls);

    internal ImmutableArray<Element> GetTagCandidates(string tag) => Lookup(_tags, tag);

    // A missing key must give an empty array, never default(ImmutableArray<T>): the default value
    // throws on Length and on enumeration, which turned every indexed query for an absent id,
    // class or tag into an exception.
    private static ImmutableArray<Element> Lookup(FrozenDictionary<string, ImmutableArray<Element>> map, string? key) =>
        key is not null && map.TryGetValue(key, out var list) ? list : ImmutableArray<Element>.Empty;
}
