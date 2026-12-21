namespace NkkinParser;

/// <summary>
/// Parses HTML <c>srcset</c> image candidate strings per WHATWG 4.8.4.3.7 so commas inside
/// URLs (such as <c>data:image/png;base64,...</c> or CDN transform paths like <c>/w_300,c_scale/a.jpg</c>)
/// are preserved instead of splitting the URL.
/// </summary>
internal static class SrcsetParser
{
    public static List<(string Url, string Descriptor)> Parse(string srcset)
    {
        var results = new List<(string Url, string Descriptor)>();
        if (string.IsNullOrEmpty(srcset)) return results;

        ReadOnlySpan<char> s = srcset.AsSpan();
        int i = 0;

        while (i < s.Length)
        {
            // 1. Skip leading ASCII whitespace and commas.
            while (i < s.Length && (HtmlUtils.IsHtmlSpace(s[i]) || s[i] == ',')) i++;
            if (i >= s.Length) break;

            // 2. Collect URL until ASCII whitespace.
            int urlStart = i;
            while (i < s.Length && !HtmlUtils.IsHtmlSpace(s[i])) i++;
            int urlEnd = i;

            // 3. If URL ends with ',', strip trailing commas and emit with no descriptor.
            if (urlEnd > urlStart && s[urlEnd - 1] == ',')
            {
                while (urlEnd > urlStart && s[urlEnd - 1] == ',') urlEnd--;
                if (urlEnd > urlStart)
                    results.Add((s.Slice(urlStart, urlEnd - urlStart).ToString(), string.Empty));
                continue;
            }

            string url = s.Slice(urlStart, urlEnd - urlStart).ToString();

            // 4. Otherwise collect descriptors until a top-level comma (respecting parentheses).
            while (i < s.Length && HtmlUtils.IsHtmlSpace(s[i])) i++;
            int descStart = i;
            int parenDepth = 0;
            while (i < s.Length)
            {
                char c = s[i];
                if (c == '(') parenDepth++;
                else if (c == ')' && parenDepth > 0) parenDepth--;
                else if (c == ',' && parenDepth == 0) break;
                i++;
            }

            string descriptor = s.Slice(descStart, i - descStart).Trim().ToString();
            results.Add((url, descriptor));
            if (i < s.Length && s[i] == ',') i++;
        }

        return results;
    }
}
