namespace NkkinParser.Selectors;

/// <summary>One compound selector plus its link (combinator and left-hand side) in a selector chain.</summary>
public record class Selector(CompoundSelector Compound, Combinator Combinator = Combinator.Descendant, Selector? Next = null);

/// <summary>How an attribute selector compares values.</summary>
public enum AttributeOperator : byte
{
    /// <summary>Attribute is present.</summary>
    Exists,
    /// <summary>Exactly equal.</summary>
    Equals,
    /// <summary>Not equal.</summary>
    NotEquals,
    /// <summary>Whitespace-separated word match (<c>~=</c>).</summary>
    Includes,
    /// <summary>Contains the value (<c>*=</c>).</summary>
    Substring,
    /// <summary>Alias of <see cref="Substring"/>.</summary>
    Contains = Substring,
    /// <summary>Starts with the value (<c>^=</c>).</summary>
    StartsWith,
    /// <summary>Ends with the value (<c>$=</c>).</summary>
    EndsWith,
    /// <summary>Equal or followed by a hyphen (<c>|=</c>).</summary>
    DashMatch
}

/// <summary>An attribute condition such as <c>[href^=http]</c>.</summary>
public readonly record struct AttributeFilter(string Name, string Value, AttributeOperator Operator, bool CaseInsensitive = false)
{
    // No i/s flag and the attribute is one whose value HTML compares ASCII case-insensitively on HTML
    // elements (type, lang, dir, rel, ...): [type=checkbox] matches type="Checkbox", as in browsers.
    // Set by the parser; an explicit "s" flag leaves it off.
    internal bool HtmlCaseInsensitive { get; init; }

    // A second id in one compound (#a#b), kept as an [id=b] filter: an id selector, so it follows the
    // document's quirks mode like the first.
    internal bool IdSelector { get; init; }
}

/// <summary>The supported pseudo-classes.</summary>
public enum PseudoClassType : byte
{
    /// <summary><c>:first-child</c>.</summary>
    FirstChild,
    /// <summary><c>:last-child</c>.</summary>
    LastChild,
    /// <summary><c>:nth-child()</c>.</summary>
    NthChild,
    /// <summary><c>:not()</c>.</summary>
    Not,
    /// <summary><c>:first-of-type</c>.</summary>
    FirstOfType,
    /// <summary><c>:last-of-type</c>.</summary>
    LastOfType,
    /// <summary><c>:nth-of-type()</c>.</summary>
    NthOfType,
    /// <summary><c>:nth-last-child()</c>.</summary>
    NthLastChild,
    /// <summary><c>:nth-last-of-type()</c>.</summary>
    NthLastOfType,
    /// <summary><c>:only-child</c>.</summary>
    OnlyChild,
    /// <summary><c>:only-of-type</c>.</summary>
    OnlyOfType,
    /// <summary><c>:empty</c>.</summary>
    Empty,
    /// <summary><c>:root</c>.</summary>
    Root,
    /// <summary>A pseudo-class this engine does not implement; it never matches.</summary>
    Unsupported,
    /// <summary><c>:is()</c>: matches any selector in the list.</summary>
    Is,
    /// <summary><c>:where()</c>: same matching as <c>:is()</c> (specificity is irrelevant here).</summary>
    Where,
    /// <summary><c>:has()</c>: some element related by the relative selector matches (<c>li:has(> a)</c>).</summary>
    Has,
    /// <summary><c>:scope</c>: the element a query is run on, or the root element for document queries.</summary>
    Scope,
    /// <summary><c>:checked</c>: a checked checkbox or radio button, or a selected option.</summary>
    Checked,
    /// <summary><c>:disabled</c>: a disabled form control (including controls inside a disabled fieldset).</summary>
    Disabled,
    /// <summary><c>:enabled</c>: a form control that is not disabled.</summary>
    Enabled,
    /// <summary><c>:required</c>: an input, select or textarea with the <c>required</c> attribute.</summary>
    Required,
    /// <summary><c>:optional</c>: an input, select or textarea without the <c>required</c> attribute.</summary>
    Optional,
    /// <summary><c>:link</c> / <c>:any-link</c>: an <c>a</c> or <c>area</c> element with an <c>href</c>.</summary>
    AnyLink,
    /// <summary><c>:read-only</c>: an element that is not user-editable.</summary>
    ReadOnly,
    /// <summary><c>:read-write</c>: an editable text field, textarea or <c>contenteditable</c> element.</summary>
    ReadWrite,
    /// <summary>Extension (as in jQuery): <c>:contains("text")</c> matches elements whose text contains the argument (case-sensitive).</summary>
    Contains,
    /// <summary><c>:placeholder-shown</c>: an input or textarea with a <c>placeholder</c> and an empty value.</summary>
    PlaceholderShown,
    /// <summary><c>:lang(en, "de-*")</c>: the element's language (the nearest <c>lang</c> or <c>xml:lang</c>) matches one of the ranges.</summary>
    Lang,
    /// <summary><c>:dir(ltr)</c> or <c>:dir(rtl)</c>: the element's direction from the nearest <c>dir</c> attribute (<c>auto</c> looks at the text).</summary>
    Dir,
    /// <summary><c>:default</c>: a checkbox or radio with <c>checked</c>, an option with <c>selected</c>, or a form's first submit button.</summary>
    Default,
    /// <summary><c>:in-range</c>: a number, range or date-like input with <c>min</c>/<c>max</c> whose value is within them.</summary>
    InRange,
    /// <summary><c>:out-of-range</c>: a number, range or date-like input whose value is below <c>min</c> or above <c>max</c>.</summary>
    OutOfRange,
    /// <summary><c>:open</c>: a <c>details</c> or <c>dialog</c> element with the <c>open</c> attribute.</summary>
    Open,
    /// <summary><c>:heading</c> and <c>:heading(1, 2)</c>: <c>h1</c>–<c>h6</c>, or only the given levels.</summary>
    Heading,
    /// <summary><c>:defined</c>: every element except custom elements (names with a hyphen), since no script defines them.</summary>
    Defined
}

/// <summary>A pseudo-class condition such as <c>:nth-child(2n+1)</c>.</summary>
public readonly record struct PseudoClassFilter(
    PseudoClassType Type,
    string Argument = "",
    Selector? InnerSelector = null,
    int NthA = 0,
    int NthB = int.MinValue,
    Selector[]? InnerSelectors = null)
{
    /// <summary>
    /// Every branch of the selector-list argument of <c>:not()</c>, <c>:is()</c>, <c>:where()</c> and
    /// <c>:has()</c>, and the <c>of S</c> filter of <c>:nth-child(An+B of S)</c>. For <c>:has()</c> each
    /// branch is anchored at <c>:scope</c> (<c>:has(> a)</c> is stored as <c>:scope > a</c>).
    /// </summary>
    public Selector[]? InnerSelectors { get; init; } = InnerSelectors ?? (InnerSelector is null ? null : [InnerSelector]);
}

/// <summary>A tag/id/class/attribute/pseudo-class group with no combinators.</summary>
public readonly record struct CompoundSelector(
    string TagName = "",
    string Id = "",
    string[] Classes = null!,
    AttributeFilter[] Attributes = null!,
    PseudoClassFilter[] PseudoClasses = null!)
{
    /// <summary>A bloom-filter mask of the required classes for fast rejection.</summary>
    public ulong ClassBloom { get; } = ComputeBloom(Classes ?? []);

    private static ulong ComputeBloom(string[] classes)
    {
        ulong bloom = 0;
        foreach (var cls in classes)
        {
            uint h = 2166136261u;
            foreach (char c in cls) h = (h ^ c) * 16777619u;
            bloom |= 1UL << (int)(h & 63);
        }
        return bloom;
    }
}

/// <summary>How a compound selector relates to the next one in the chain.</summary>
public enum Combinator : byte
{
    /// <summary>Whitespace: any descendant.</summary>
    Descendant,
    /// <summary>The <c>></c> combinator: direct child.</summary>
    Child,
    /// <summary>The <c>+</c> combinator: adjacent sibling.</summary>
    NextSibling,
    /// <summary>The <c>~</c> combinator: any later sibling.</summary>
    SubsequentSibling
}