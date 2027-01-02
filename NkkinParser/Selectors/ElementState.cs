namespace NkkinParser.Selectors;

// The markup-based rules behind :lang(), :dir() and :heading(). Like FormState, these read attributes
// and text only; nothing here allocates per element.
internal static class ElementState
{
    // :lang(ranges): the element's language is the nearest xml:lang or lang attribute on it or an
    // ancestor. Each range is matched with RFC 4647 extended filtering, ASCII case-insensitively:
    // "en" matches "en" and "en-US", "*-CH" matches "de-CH", and "*" matches any language.
    public static bool MatchesLang(Element element, string ranges)
    {
        ReadOnlySpan<char> language = default;
        bool found = false;
        for (Element? e = element; e is not null && !found; e = e.Parent as Element)
        {
            var attributes = e.ReadAttributes;
            if (attributes.TryGetSpan("xml:lang", out language) || attributes.TryGetSpan("lang", out language)) found = true;
        }
        language = language.Trim();
        if (language.IsEmpty) return false;

        var list = ranges.AsSpan();
        while (!list.IsEmpty)
        {
            int comma = list.IndexOf(',');
            var range = comma < 0 ? list : list[..comma];
            list = comma < 0 ? default : list[(comma + 1)..];
            if (ExtendedFilter(range, language)) return true;
        }
        return false;
    }

    private static bool ExtendedFilter(ReadOnlySpan<char> range, ReadOnlySpan<char> tag)
    {
        var r = new Subtags(range);
        var t = new Subtags(tag);
        if (!r.Next(out var first) || !t.Next(out var tagFirst)) return false;
        if (!(first is "*" || first.Equals(tagFirst, StringComparison.OrdinalIgnoreCase))) return false;

        bool haveTag = t.Next(out var current);
        while (r.Next(out var want))
        {
            if (want is "*") continue;
            while (true)
            {
                if (!haveTag) return false;
                if (want.Equals(current, StringComparison.OrdinalIgnoreCase))
                {
                    haveTag = t.Next(out current);
                    break;
                }
                if (current.Length == 1) return false; // a singleton (extension or private use) ends the search
                haveTag = t.Next(out current);
            }
        }
        return true;
    }

    private ref struct Subtags(ReadOnlySpan<char> value)
    {
        private ReadOnlySpan<char> _rest = value;

        public bool Next(out ReadOnlySpan<char> subtag)
        {
            if (_rest.IsEmpty)
            {
                subtag = default;
                return false;
            }
            int dash = _rest.IndexOf('-');
            subtag = dash < 0 ? _rest : _rest[..dash];
            _rest = dash < 0 ? default : _rest[(dash + 1)..];
            return true;
        }
    }

    // :dir(ltr|rtl): the direction from the nearest dir attribute (ltr, rtl or auto) on the element or
    // an ancestor, ltr when there is none. dir=auto (and a <bdi> without dir) takes the direction of
    // the first strong character in the text (Hebrew and Arabic scripts are rtl), else ltr.
    public static bool IsDirection(Element element, bool rtl)
    {
        for (Element? e = element; e is not null; e = e.Parent as Element)
        {
            var attributes = e.ReadAttributes;
            if (attributes.TryGetSpan("dir", out var dir))
            {
                dir = dir.Trim();
                if (dir.Equals("rtl", StringComparison.OrdinalIgnoreCase)) return rtl;
                if (dir.Equals("ltr", StringComparison.OrdinalIgnoreCase)) return !rtl;
                if (dir.Equals("auto", StringComparison.OrdinalIgnoreCase)) return AutoIsRtl(e) == rtl;
            }
            if (e.Namespace == ElementNamespace.Html && e.TagName == "bdi")
            {
                return AutoIsRtl(e) == rtl;
            }
        }
        return !rtl;
    }

    private static bool AutoIsRtl(Element element)
    {
        if (element.Namespace == ElementNamespace.Html)
        {
            if (element.TagName == "input")
                return element.ReadAttributes.TryGetSpan("value", out var v) && FirstStrongIsRtl(v) == true;
            if (element.TagName == "textarea")
            {
                for (var child = element.FirstChild; child is not null; child = child.NextSibling)
                {
                    if (child is Text text && FirstStrongIsRtl(text.Data) is { } rtl) return rtl;
                }
                return false;
            }
        }

        // HTML spec: walk descendant text nodes iteratively, skipping <script>, <style>, <textarea>,
        // <bdi>, <template>, and any descendant with a valid dir attribute (ltr, rtl, auto).
        Node? node = element.FirstChild;
        while (node is not null)
        {
            bool enterChildren = true;
            if (node is Text text)
            {
                if (FirstStrongIsRtl(text.Data) is { } rtl) return rtl;
                enterChildren = false;
            }
            else if (node is Element child)
            {
                if (child.IsTemplate ||
                    (child.Namespace == ElementNamespace.Html && child.TagName is "bdi" or "script" or "style" or "textarea") ||
                    HasValidDirAttribute(child))
                {
                    enterChildren = false;
                }
            }
            else
            {
                enterChildren = false;
            }

            if (enterChildren && node.FirstChild is { } first)
            {
                node = first;
                continue;
            }

            while (node is not null && !ReferenceEquals(node, element))
            {
                if (node.NextSibling is { } next) { node = next; break; }
                node = node.Parent;
            }
            if (ReferenceEquals(node, element)) break;
        }
        return false;
    }

    private static bool HasValidDirAttribute(Element element)
    {
        if (!element.ReadAttributes.TryGetSpan("dir", out var dir)) return false;
        dir = dir.Trim();
        return dir.Equals("ltr", StringComparison.OrdinalIgnoreCase)
            || dir.Equals("rtl", StringComparison.OrdinalIgnoreCase)
            || dir.Equals("auto", StringComparison.OrdinalIgnoreCase);
    }

    private static bool? FirstStrongIsRtl(ReadOnlySpan<char> text)
    {
        foreach (char c in text)
        {
            if (c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFDFF' or >= '\uFE70' and <= '\uFEFF') return true;
            if (char.IsLetter(c)) return false;
        }
        return null;
    }

    // :heading and :heading(levels): an HTML h1-h6, optionally only the given levels ("1,2").
    public static bool IsHeading(Element element, string levels)
    {
        if (element.Namespace != ElementNamespace.Html) return false;
        var tag = element.TagName;
        if (tag.Length != 2 || tag[0] != 'h' || tag[1] is < '1' or > '6') return false;
        return levels.Length == 0 || levels.AsSpan().IndexOf(tag[1]) >= 0;
    }
}
