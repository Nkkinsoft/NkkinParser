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
        if (attributes.TryGetSpan("form", out var formId))
        {
            // HTML spec: a present empty form="" attribute resolves to no form owner.
            if (formId.IsEmpty) return false;
            var root = element.OwnerDocument;
            if (root is not null)
            {
                var firstWithId = FindFirstById(root, formId);
                if (firstWithId is { Namespace: ElementNamespace.Html, TagName: "form" })
                    form = firstWithId;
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

        // Only walk the whole document when the form owns a non-empty id that external form="id" controls can target.
        bool ownsFormId = form.ReadAttributes.TryGetSpan("id", out var formOwnId) && !formOwnId.IsEmpty
            && form.OwnerDocument is { } ownerDoc && ReferenceEquals(FindFirstById(ownerDoc, formOwnId), form);

        var inForm = new Node.ElementWalker(ownsFormId ? form.OwnerDocument! : form);
        for (var e = inForm.Next(); e is not null; e = inForm.Next())
        {
            if (!IsSubmitButton(e)) continue;
            bool sameOwner;
            if (e.ReadAttributes.TryGetSpan("form", out var otherForm))
                sameOwner = ownsFormId && !otherForm.IsEmpty && formOwnId.SequenceEqual(otherForm);
            else
                sameOwner = SameNearestForm(e, form);
            if (sameOwner) return ReferenceEquals(e, element);
        }
        return false;
    }

    private static Element? FindFirstById(Document doc, ReadOnlySpan<char> id)
    {
        var walker = new Node.ElementWalker(doc);
        for (var e = walker.Next(); e is not null; e = walker.Next())
            if (e.ReadAttributes.TryGetSpan("id", out var candidate) && candidate.SequenceEqual(id)) return e;
        return null;
    }

    private static bool SameNearestForm(Element control, Element form)
    {
        for (var p = control.Parent as Element; p is not null; p = p.Parent as Element)
            if (p.Namespace == ElementNamespace.Html && p.TagName == "form") return ReferenceEquals(p, form);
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

    // :in-range / :out-of-range: inputs whose type has range limits, with a valid min or max. An empty or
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

        if (numeric)
        {
            double lo = 0, hi = 0;
            bool hasMin = !min.IsEmpty && double.TryParse(min, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out lo) && double.IsFinite(lo);
            bool hasMax = !max.IsEmpty && double.TryParse(max, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out hi) && double.IsFinite(hi);
            if (!hasMin && !hasMax) return type == "range" ? Range.In : Range.None;

            if (!attributes.TryGetSpan("value", out var rawVal) || rawVal.Trim().IsEmpty) return Range.In;
            if (!double.TryParse(rawVal.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v))
                return Range.In;

            if (hasMin && v < lo) return Range.Out;
            if (hasMax && v > hi) return Range.Out;
            return Range.In;
        }

        long minKey = 0, maxKey = 0;
        bool hasDateMin = !min.IsEmpty && TryParseDateLike(type, min, out minKey);
        bool hasDateMax = !max.IsEmpty && TryParseDateLike(type, max, out maxKey);
        if (!hasDateMin && !hasDateMax) return Range.None;

        if (!attributes.TryGetSpan("value", out var value) || value.Trim().IsEmpty) return Range.In;
        if (!TryParseDateLike(type, value.Trim(), out long valKey)) return Range.In;

        bool reversedTime = type == "time" && hasDateMin && hasDateMax && minKey > maxKey;
        if (reversedTime) return valKey >= minKey || valKey <= maxKey ? Range.In : Range.Out;
        if (hasDateMin && valKey < minKey) return Range.Out;
        if (hasDateMax && valKey > maxKey) return Range.Out;
        return Range.In;
    }

    private static bool TryParseDateLike(string type, ReadOnlySpan<char> span, out long key)
    {
        key = 0;
        switch (type)
        {
            case "month":
                return TryParseMonth(span, out key);
            case "date":
                return TryParseDate(span, out key);
            case "week":
                return TryParseWeek(span, out key);
            case "time":
                return TryParseTime(span, out key);
            case "datetime-local":
            {
                int sep = span.IndexOfAny('T', 't', ' ');
                if (sep <= 0 || sep + 1 >= span.Length) return false;
                if (!TryParseDate(span[..sep], out long dateKey)) return false;
                if (!TryParseTime(span[(sep + 1)..], out long timeKey)) return false;
                key = dateKey * 86_400_000L + timeKey;
                return true;
            }
            default:
                return false;
        }
    }

    private static bool TryParseMonth(ReadOnlySpan<char> span, out long key)
    {
        key = 0;
        int dash = span.IndexOf('-');
        if (dash < 4 || span.Length != dash + 3) return false;
        if (!TryParseDigits(span[..dash], out int year) || year < 1) return false;
        if (!TryParseDigits(span[(dash + 1)..], out int month) || month is < 1 or > 12) return false;
        key = year * 12L + month;
        return true;
    }

    private static bool TryParseDate(ReadOnlySpan<char> span, out long key)
    {
        key = 0;
        int dash1 = span.IndexOf('-');
        if (dash1 < 4 || span.Length != dash1 + 6 || span[dash1 + 3] != '-') return false;
        if (!TryParseDigits(span[..dash1], out int year) || year < 1 || year > 9999) return false;
        if (!TryParseDigits(span.Slice(dash1 + 1, 2), out int month) || month is < 1 or > 12) return false;
        if (!TryParseDigits(span.Slice(dash1 + 4, 2), out int day) || day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
        key = new DateOnly(year, month, day).DayNumber;
        return true;
    }

    private static bool TryParseWeek(ReadOnlySpan<char> span, out long key)
    {
        key = 0;
        int dash = span.IndexOf('-');
        if (dash < 4 || span.Length != dash + 4 || span[dash + 1] != 'W') return false;
        if (!TryParseDigits(span[..dash], out int year) || year < 1) return false;
        if (!TryParseDigits(span[(dash + 2)..], out int week) || week is < 1 or > 53) return false;
        key = year * 100L + week;
        return true;
    }

    // Returns milliseconds since midnight (0 .. 86,399,999).
    private static bool TryParseTime(ReadOnlySpan<char> span, out long key)
    {
        key = 0;
        if (span.Length < 5 || span[2] != ':') return false;
        if (!TryParseDigits(span[..2], out int hour) || hour is < 0 or > 23) return false;
        if (!TryParseDigits(span.Slice(3, 2), out int minute) || minute is < 0 or > 59) return false;
        int second = 0, millis = 0;
        if (span.Length > 5)
        {
            if (span.Length < 8 || span[5] != ':') return false;
            if (!TryParseDigits(span.Slice(6, 2), out second) || second is < 0 or > 59) return false;
            if (span.Length > 8)
            {
                if (span[8] != '.' || span.Length < 10 || span.Length > 12) return false;
                var frac = span[9..];
                if (!TryParseDigits(frac, out int f)) return false;
                millis = frac.Length switch { 1 => f * 100, 2 => f * 10, _ => f };
            }
        }
        key = ((hour * 60L + minute) * 60L + second) * 1000L + millis;
        return true;
    }

    private static bool TryParseDigits(ReadOnlySpan<char> span, out int value)
    {
        value = 0;
        if (span.IsEmpty) return false;
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (!char.IsAsciiDigit(c)) return false;
            value = value * 10 + (c - '0');
        }
        return true;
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
