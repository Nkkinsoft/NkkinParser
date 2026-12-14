using System.Collections.Frozen;

namespace NkkinParser;

/// <summary>The namespace an <see cref="Element"/> belongs to.</summary>
public enum ElementNamespace : byte
{
    /// <summary>An ordinary HTML element.</summary>
    Html,
    /// <summary>An element inside an inline <c>&lt;svg&gt;</c>.</summary>
    Svg,
    /// <summary>An element inside an inline <c>&lt;math&gt;</c>.</summary>
    MathMl,
}

/// <summary>Rules for SVG and MathML content embedded in HTML (WHATWG "foreign content").</summary>
internal static class ForeignContent
{
    // The tokenizer lower-cases every name; these restore the camelCase SVG spells them with.
    private static readonly FrozenDictionary<string, string> SvgTags = Lower(
        "altGlyph", "altGlyphDef", "altGlyphItem", "animateColor", "animateMotion", "animateTransform", "clipPath",
        "feBlend", "feColorMatrix", "feComponentTransfer", "feComposite", "feConvolveMatrix", "feDiffuseLighting",
        "feDisplacementMap", "feDistantLight", "feDropShadow", "feFlood", "feFuncA", "feFuncB", "feFuncG", "feFuncR",
        "feGaussianBlur", "feImage", "feMerge", "feMergeNode", "feMorphology", "feOffset", "fePointLight",
        "feSpecularLighting", "feSpotLight", "feTile", "feTurbulence", "foreignObject", "glyphRef", "linearGradient",
        "radialGradient", "textPath");

    private static readonly FrozenDictionary<string, string> SvgAttributes = Lower(
        "attributeName", "attributeType", "baseFrequency", "baseProfile", "calcMode", "clipPathUnits",
        "diffuseConstant", "edgeMode", "filterUnits", "glyphRef", "gradientTransform", "gradientUnits", "kernelMatrix",
        "kernelUnitLength", "keyPoints", "keySplines", "keyTimes", "lengthAdjust", "limitingConeAngle", "markerHeight",
        "markerUnits", "markerWidth", "maskContentUnits", "maskUnits", "numOctaves", "pathLength", "patternContentUnits",
        "patternTransform", "patternUnits", "pointsAtX", "pointsAtY", "pointsAtZ", "preserveAlpha",
        "preserveAspectRatio", "primitiveUnits", "refX", "refY", "repeatCount", "repeatDur", "requiredExtensions",
        "requiredFeatures", "specularConstant", "specularExponent", "spreadMethod", "startOffset", "stdDeviation",
        "stitchTiles", "surfaceScale", "systemLanguage", "tableValues", "targetX", "targetY", "textLength", "viewBox",
        "viewTarget", "xChannelSelector", "yChannelSelector", "zoomAndPan");

    private static readonly FrozenDictionary<string, string> MathAttributes = Lower("definitionURL");

    private static FrozenDictionary<string, string> Lower(params string[] names) =>
        names.ToFrozenDictionary(n => n.ToLowerInvariant(), n => n, StringComparer.Ordinal);

    public static string AdjustTagName(ElementNamespace ns, string lowerName) =>
        ns == ElementNamespace.Svg && SvgTags.TryGetValue(lowerName, out var cased) ? cased : lowerName;

    /// <summary>Restores the case of SVG/MathML attribute names that HTML tokenizing lower-cased.</summary>
    public static void AdjustAttributes(Element element)
    {
        var map = element.Namespace == ElementNamespace.Svg ? SvgAttributes : MathAttributes;
        var attrs = element.ReadAttributes;
        if (attrs.Count == 0) return;

        bool needsWork = false;
        for (int i = 0; i < attrs.Count; i++)
        {
            if (map.ContainsKey(attrs.GetNameAt(i))) { needsWork = true; break; }
        }
        if (!needsWork) return;

        var pairs = new (string Name, string Value)[attrs.Count];
        for (int i = 0; i < pairs.Length; i++) pairs[i] = (attrs.GetNameAt(i), attrs.GetValueSpanAt(i).ToString());
        attrs.Clear();
        foreach (var (name, value) in pairs)
            attrs.Add(map.TryGetValue(name, out var cased) ? cased : name, value);
    }

    /// <summary>Start tags that end foreign content and continue as ordinary HTML.</summary>
    public static bool IsBreakout(string tag) =>
        tag is "b" or "big" or "blockquote" or "body" or "br" or "center" or "code" or "dd" or "div" or "dl" or "dt"
            or "em" or "embed" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "head" or "hr" or "i" or "img"
            or "li" or "listing" or "menu" or "meta" or "nobr" or "ol" or "p" or "pre" or "ruby" or "s" or "small"
            or "span" or "strong" or "strike" or "sub" or "sup" or "table" or "tt" or "u" or "ul" or "var";

    public static bool IsMathTextIntegrationPoint(Element e) =>
        e.Namespace == ElementNamespace.MathMl && e.TagName is "mi" or "mo" or "mn" or "ms" or "mtext";

    public static bool IsHtmlIntegrationPoint(Element e)
    {
        if (e.Namespace == ElementNamespace.Svg) return e.TagName is "foreignObject" or "desc" or "title";
        if (e.Namespace == ElementNamespace.MathMl && e.TagName == "annotation-xml")
        {
            return e.ReadAttributes.TryGetSpan("encoding", out var enc) &&
                   (enc.Equals("text/html", StringComparison.OrdinalIgnoreCase) ||
                    enc.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase));
        }
        return false;
    }
}
