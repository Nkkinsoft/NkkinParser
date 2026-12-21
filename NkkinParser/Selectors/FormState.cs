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

    // :default: checked checkboxes and radios, selected options, and the first submit button of a form.
    public static bool IsDefault(Element element)
    {
        if (element.Namespace != ElementNamespace.Html) return false;
        var attributes = element.ReadAttributes;
        switch (element.TagName)
        {
            case "option":
                return attributes.Contains("selected");
            case "input" when InputType(element) is "checkbox" or "radio":
                return attributes.Contains("checked");
        }
        if (!IsSubmitButton(element)) return false;

        // The form owner: the form named by the form attribute, else the nearest form ancestor.
        Element? form = null;
        if (attributes.TryGetSpan("form", out var formId) && !formId.IsEmpty)
        {
            var root = element.OwnerDocument;
            if (root is not null)
            {
                var walker = new Node.ElementWalker(root);
                for (var e = walker.Next(); e is not null; e = walker.Next())
                    if (e.TagName == "form" && e.ReadAttributes.TryGetSpan("id", out var id) && id.SequenceEqual(formId)) { form = e; break; }
            }
        }
        else
        {
            for (var p = element.Parent as Element; p != null; p = p.Parent as Element)
            {
                if (p.Namespace == ElementNamespace.Html && p.TagName == "form") { form = p; break; }
            }
        }
        if (form is null) return false;

        // The first submit button in tree order whose form owner is that form.
        var inForm = new Node.ElementWalker(form.OwnerDocument is { } doc ? doc : form);
        for (var e = inForm.Next(); e is not null; e = inForm.Next())
        {
            if (!IsSubmitButton(e)) continue;
            bool sameOwner = e.ReadAttributes.TryGetSpan("form", out var otherForm) && !otherForm.IsEmpty
                ? form.ReadAttributes.TryGetSpan("id", out var formOwnId) && formOwnId.SequenceEqual(otherForm)
                : form.Contains(e);
            if (sameOwner) return ReferenceEquals(e, element);
        }
        return false;
    }

    private static bool IsSubmitButton(Element element) =>
        element.Namespace == ElementNamespace.Html && element.TagName switch
        {
            "button" => !element.ReadAttributes.TryGetSpan("type", out var type) || type.IsEmpty
                        || type.Trim().Equals("submit", StringComparison.OrdinalIgnoreCase)
                        || !(type.Trim().Equals("button", StringComparison.OrdinalIgnoreCase) || type.Trim().Equals("reset", StringComparison.OrdinalIgnoreCase)),
            "input" => InputType(element) is "submit" or "image",
            _ => false,
        };

    public enum Range { None, In, Out }

    // :in-range / :out-of-range: inputs whose type has range limits, with a min or max. An empty or
    // unparsable value is in range, as in browsers (no underflow or overflow can be shown).
    public static Range RangeState(Element element)
    {
        if (element.Namespace != ElementNamespace.Html || element.TagName != "input") return Range.None;
        string type = InputType(element);
        bool numeric = type is "number" or "range";
        bool dateLike = type is "date" or "month" or "week" or "time" or "datetime-local";
        if (!numeric && !dateLike) return Range.None;

        var attributes = element.ReadAttributes;
        if (IsDisabled(element) || attributes.Contains("readonly")) return Range.None; // not validated
        attributes.TryGetSpan("min", out var min);
        attributes.TryGetSpan("max", out var max);
        min = min.Trim();
        max = max.Trim();
        if (min.IsEmpty && max.IsEmpty) return type == "range" ? Range.In : Range.None; // range defaults to 0..100

        if (!attributes.TryGetSpan("value", out var value) || value.Trim().IsEmpty) return Range.In;
        value = value.Trim();

        if (numeric)
        {
            if (!double.TryParse(value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) return Range.In;
            if (!min.IsEmpty && double.TryParse(min, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lo) && v < lo) return Range.Out;
            if (!max.IsEmpty && double.TryParse(max, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var hi) && v > hi) return Range.Out;
            return Range.In;
        }

        // Valid date, month, week, time and local date-time strings of one type compare in text order;
        // a time range with min after max wraps around midnight.
        bool reversedTime = type == "time" && !min.IsEmpty && !max.IsEmpty && min.SequenceCompareTo(max) > 0;
        if (reversedTime) return value.SequenceCompareTo(min) >= 0 || value.SequenceCompareTo(max) <= 0 ? Range.In : Range.Out;
        if (!min.IsEmpty && value.SequenceCompareTo(min) < 0) return Range.Out;
        if (!max.IsEmpty && value.SequenceCompareTo(max) > 0) return Range.Out;
        return Range.In;
    }

    // The input's type, lower-cased, with the missing/unknown default of "text" (zero allocations).
    private static string InputType(Element input)
    {
        if (!input.ReadAttributes.TryGetSpan("type", out var raw) || raw.IsEmpty) return "text";
        var t = raw.Trim();
        return t.Length switch
        {
            3 => t.Equals("tel", StringComparison.OrdinalIgnoreCase) ? "tel"
               : t.Equals("url", StringComparison.OrdinalIgnoreCase) ? "url"
               : "text",
            4 => t.Equals("text", StringComparison.OrdinalIgnoreCase) ? "text"
               : t.Equals("date", StringComparison.OrdinalIgnoreCase) ? "date"
               : t.Equals("file", StringComparison.OrdinalIgnoreCase) ? "file"
               : t.Equals("time", StringComparison.OrdinalIgnoreCase) ? "time"
               : t.Equals("week", StringComparison.OrdinalIgnoreCase) ? "week"
               : "text",
            5 => t.Equals("radio", StringComparison.OrdinalIgnoreCase) ? "radio"
               : t.Equals("email", StringComparison.OrdinalIgnoreCase) ? "email"
               : t.Equals("color", StringComparison.OrdinalIgnoreCase) ? "color"
               : t.Equals("image", StringComparison.OrdinalIgnoreCase) ? "image"
               : t.Equals("month", StringComparison.OrdinalIgnoreCase) ? "month"
               : t.Equals("range", StringComparison.OrdinalIgnoreCase) ? "range"
               : t.Equals("reset", StringComparison.OrdinalIgnoreCase) ? "reset"
               : "text",
            6 => t.Equals("submit", StringComparison.OrdinalIgnoreCase) ? "submit"
               : t.Equals("button", StringComparison.OrdinalIgnoreCase) ? "button"
               : t.Equals("hidden", StringComparison.OrdinalIgnoreCase) ? "hidden"
               : t.Equals("number", StringComparison.OrdinalIgnoreCase) ? "number"
               : t.Equals("search", StringComparison.OrdinalIgnoreCase) ? "search"
               : "text",
            8 => t.Equals("checkbox", StringComparison.OrdinalIgnoreCase) ? "checkbox"
               : t.Equals("password", StringComparison.OrdinalIgnoreCase) ? "password"
               : "text",
            14 => t.Equals("datetime-local", StringComparison.OrdinalIgnoreCase) ? "datetime-local" : "text",
            _ => "text",
        };
    }

    private static Element? FirstLegend(Element fieldset)
    {
        for (var child = fieldset.FirstChild; child != null; child = child.NextSibling)
            if (child is Element { TagName: "legend" } legend) return legend;
        return null;
    }
}
