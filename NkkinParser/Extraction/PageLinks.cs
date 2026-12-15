namespace NkkinParser.Extraction;

/// <summary>A link of the page (<c>a</c> or <c>area</c> with an <c>href</c>).</summary>
/// <param name="Element">The link element.</param>
/// <param name="Href">The <c>href</c> as written.</param>
/// <param name="Url">The absolute URL (resolved against <c>&lt;base href&gt;</c> and <see cref="Document.BaseUri"/>), or <see langword="null"/> when it cannot be resolved.</param>
/// <param name="Text">The readable text of the link; for a link that holds only images, their <c>alt</c> text.</param>
/// <param name="Rel">The <c>rel</c> attribute, or <see langword="null"/>.</param>
/// <param name="Title">The <c>title</c> attribute, or <see langword="null"/>.</param>
public sealed record PageLink(Element Element, string Href, Uri? Url, string Text, string? Rel, string? Title)
{
    /// <summary>True when <c>rel</c> contains <c>nofollow</c>, <c>ugc</c> or <c>sponsored</c>.</summary>
    public bool IsNoFollow => HasRelToken("nofollow") || HasRelToken("ugc") || HasRelToken("sponsored");

    /// <summary>True when <c>rel</c> contains <paramref name="token"/> (ASCII case-insensitive).</summary>
    public bool HasRelToken(string token)
    {
        if (Rel is null) return false;
        foreach (var part in Rel.Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries))
            if (part.Equals(token, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>
    /// True when the link leads to another host than <paramref name="pageUrl"/> (for example the
    /// document's <see cref="Document.BaseUri"/>). Links without an absolute http(s) URL are not external.
    /// </summary>
    public bool IsExternalTo(Uri pageUrl)
    {
        ArgumentNullException.ThrowIfNull(pageUrl);
        return Url is { IsAbsoluteUri: true } url && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
            && !string.Equals(url.Host, pageUrl.Host, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>An image of the page (<c>img</c> with a <c>src</c> or <c>srcset</c>).</summary>
/// <param name="Element">The <c>img</c> element.</param>
/// <param name="Src">The <c>src</c> as written (or the first <c>srcset</c> candidate when there is no <c>src</c>).</param>
/// <param name="Url">The absolute URL, or <see langword="null"/> when it cannot be resolved.</param>
/// <param name="Alt">The <c>alt</c> text, or <see langword="null"/> when the attribute is missing.</param>
/// <param name="Width">The <c>width</c> attribute when it is a whole number.</param>
/// <param name="Height">The <c>height</c> attribute when it is a whole number.</param>
/// <param name="Candidates">Every <c>srcset</c> URL, resolved, with its descriptor (<c>2x</c>, <c>640w</c>, or empty).</param>
public sealed record PageImage(Element Element, string Src, Uri? Url, string? Alt, int? Width, int? Height,
    IReadOnlyList<(Uri Url, string Descriptor)> Candidates);
