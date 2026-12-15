namespace NkkinParser.Selectors;

// The attribute-based form-state rules behind :checked, :disabled, :enabled, :required,
// :optional, :read-write and :placeholder-shown. There is no live form state in a parsed
// document, so these read the markup the way a browser's initial state would.
internal static class FormState
{
    public static bool IsChecked(Element element)
    {
        if (element.Namespace != ElementNamespace.Html) return false;
        var attributes = element.ReadAttributes;
        return element.TagName switch
        {
            "input" => attributes.Contains("checked") && InputType(element) is "checkbox" or "radio",
            "option" => attributes.Contains("selected"),
            _ => false
        };
    }

    // Elements that :enabled/:disabled apply to at all.
    public static bool CanBeDisabled(Element element) =>
        element.Namespace == ElementNamespace.Html &&
        element.TagName is "button" or "input" or "select" or "textarea" or "optgroup" or "option" or "fieldset";

    public static bool IsDisabled(Element element)
    {
        if (element.ReadAttributes.Contains("disabled")) return true;

        // An option inside a disabled optgroup is disabled.
        if (element.TagName == "option" && element.Parent is Element { TagName: "optgroup" } group && group.ReadAttributes.Contains("disabled"))
            return true;

        if (element.TagName is "optgroup" or "option") return false;

        // A control inside a disabled fieldset is disabled, unless it sits in that fieldset's first legend.
        Element child = element;
        for (var ancestor = element.Parent as Element; ancestor != null; child = ancestor, ancestor = ancestor.Parent as Element)
        {
            if (ancestor.TagName != "fieldset" || !ancestor.ReadAttributes.Contains("disabled")) continue;
            if (child.TagName == "legend" && ReferenceEquals(child, FirstLegend(ancestor))) continue;
            return true;
        }
        return false;
    }

    public static bool IsRequirable(Element element) =>
        element.Namespace == ElementNamespace.Html &&
        (element.TagName switch
        {
            "select" or "textarea" => true,
            "input" => InputType(element) is not ("hidden" or "button" or "submit" or "reset" or "image" or "range" or "color"),
            _ => false
        });

    public static bool IsReadWrite(Element element)
    {
        if (element.Namespace != ElementNamespace.Html) return false;
        var attributes = element.ReadAttributes;

        if (element.TagName == "textarea")
            return !attributes.Contains("readonly") && !IsDisabled(element);

        if (element.TagName == "input")
        {
            return InputType(element) is "text" or "search" or "url" or "tel" or "email" or "password" or "date" or "month"
                       or "week" or "time" or "datetime-local" or "number"
                   && !attributes.Contains("readonly") && !IsDisabled(element);
        }

        // contenteditable="" / "true" / "plaintext-only" makes an element editable; "false" stops it.
        for (Element? e = element; e != null; e = e.Parent as Element)
        {
            if (!e.ReadAttributes.TryGetSpan("contenteditable", out var value)) continue;
            if (value.IsEmpty ||
                value.Equals("true", StringComparison.OrdinalIgnoreCase) ||
                value.Equals("plaintext-only", StringComparison.OrdinalIgnoreCase))
                return true;
            if (value.Equals("false", StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return false;
    }

    public static bool IsPlaceholderShown(Element element)
    {
        if (element.Namespace != ElementNamespace.Html || !element.ReadAttributes.Contains("placeholder")) return false;
        if (element.TagName == "textarea") return element.FirstChild is null || element.TextContent.Length == 0;
        if (element.TagName != "input") return false;
        if (InputType(element) is not ("text" or "search" or "url" or "tel" or "email" or "password")) return false;
        return !element.ReadAttributes.TryGetSpan("value", out var value) || value.IsEmpty;
    }

    // The input's type, lower-cased, with the missing/unknown default of "text".
    private static string InputType(Element input)
    {
        if (!input.ReadAttributes.TryGetSpan("type", out var type) || type.IsEmpty) return "text";
        var normalized = type.Trim().ToString().ToLowerInvariant();
        return normalized is "button" or "checkbox" or "color" or "date" or "datetime-local" or "email" or "file"
            or "hidden" or "image" or "month" or "number" or "password" or "radio" or "range" or "reset" or "search"
            or "submit" or "tel" or "text" or "time" or "url" or "week"
            ? normalized
            : "text";
    }

    private static Element? FirstLegend(Element fieldset)
    {
        for (var child = fieldset.FirstChild; child != null; child = child.NextSibling)
            if (child is Element { TagName: "legend" } legend) return legend;
        return null;
    }
}
