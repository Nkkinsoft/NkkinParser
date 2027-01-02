using System.Collections.Immutable;
using System.Text;

namespace NkkinParser.Extraction;

/// <summary>
/// A <c>&lt;form&gt;</c> read from the page: where it submits, how, and its fields with their values
/// as the markup sets them. <see cref="GetSubmission"/> builds the name/value pairs a browser would send,
/// the way Scrapy's <c>FormRequest.from_response</c> does.
/// </summary>
public sealed class HtmlForm
{
    internal HtmlForm(Element element, Uri? action, string method, string encoding, ImmutableArray<FormField> fields)
    {
        Element = element;
        Action = action;
        Method = method;
        EncodingType = encoding;
        Fields = fields;
    }

    /// <summary>The <c>form</c> element.</summary>
    public Element Element { get; }

    /// <summary>The form's <c>id</c>, or null.</summary>
    public string? Id => Element.GetAttribute("id") is { Length: > 0 } id ? id : null;

    /// <summary>The form's <c>name</c>, or null.</summary>
    public string? Name => Element.GetAttribute("name") is { Length: > 0 } name ? name : null;

    /// <summary>
    /// Where the form submits: <c>action</c> resolved against <c>&lt;base href&gt;</c> and
    /// <see cref="Document.BaseUri"/> (the page itself when the form has no action), or null when no
    /// absolute URL can be made.
    /// </summary>
    public Uri? Action { get; }

    /// <summary>The method in lower case: <c>get</c> (the default), <c>post</c> or <c>dialog</c>.</summary>
    public string Method { get; }

    /// <summary>
    /// The encoding type: <c>application/x-www-form-urlencoded</c> (the default), <c>multipart/form-data</c>
    /// or <c>text/plain</c>.
    /// </summary>
    public string EncodingType { get; }

    /// <summary>Every control of the form in tree order, including controls outside it that name it with <c>form="id"</c>.</summary>
    public ImmutableArray<FormField> Fields { get; }

    /// <summary>The first field named <paramref name="name"/> (case-sensitive), or null.</summary>
    public FormField? this[string name]
    {
        get
        {
            foreach (var field in Fields)
                if (field.Name == name) return field;
            return null;
        }
    }

    /// <summary>
    /// The name/value pairs a browser would submit, in order: named, enabled controls; checkboxes and
    /// radios only when checked; the selected options of a select (the first enabled option of a
    /// single-choice select when none is selected); buttons only for <paramref name="submitter"/>.
    /// </summary>
    /// <param name="values">
    /// Values to use instead of the page's, by field name, as in Scrapy's <c>formdata</c>: a name the form
    /// has gets its value replaced (every field of that name is replaced by one pair), and a name it does
    /// not have is added at the end. A null value removes the field.
    /// </param>
    /// <param name="submitter">
    /// The name of the submit button to press. Its name and value are included (for an image button,
    /// <c>name.x</c> and <c>name.y</c> set to 0). Null presses none.
    /// </param>
    public IReadOnlyList<KeyValuePair<string, string>> GetSubmission(
        IReadOnlyDictionary<string, string?>? values = null, string? submitter = null)
    {
        var pairs = new List<KeyValuePair<string, string>>();
        var replaced = new HashSet<string>(StringComparer.Ordinal);
        bool submitterUsed = false;

        foreach (var field in Fields)
        {
            if (field.Name.Length == 0 || field.IsDisabled || field.InDatalist) continue;

            if (values is not null && values.TryGetValue(field.Name, out var overridden))
            {
                if (replaced.Add(field.Name) && overridden is not null) pairs.Add(new(field.Name, overridden));
                continue;
            }

            switch (field.Kind)
            {
                case FormFieldKind.Button:
                    if (submitter is null || submitterUsed || field.Name != submitter || field.Type is not ("submit" or "image")) break;
                    submitterUsed = true;
                    if (field.Type == "image")
                    {
                        pairs.Add(new(field.Name + ".x", "0"));
                        pairs.Add(new(field.Name + ".y", "0"));
                    }
                    else
                    {
                        pairs.Add(new(field.Name, field.Value));
                    }
                    break;
                case FormFieldKind.Checkable:
                    if (field.IsChecked) pairs.Add(new(field.Name, field.Value));
                    break;
                case FormFieldKind.Select:
                    foreach (var option in field.SelectedOptions) pairs.Add(new(field.Name, option));
                    break;
                default:
                    pairs.Add(new(field.Name, field.Type == "hidden" && field.Name.Equals("_charset_", StringComparison.OrdinalIgnoreCase) ? "UTF-8" : field.Value));
                    break;
            }
        }

        if (values is not null)
        {
            foreach (var (name, value) in values)
                if (value is not null && !replaced.Contains(name)) pairs.Add(new(name, value));
        }
        return pairs;
    }

    /// <summary>
    /// <see cref="GetSubmission"/> encoded as <c>application/x-www-form-urlencoded</c> (<c>a=1&amp;b=x+y</c>),
    /// ready for a POST body or, for a GET form, the query string.
    /// </summary>
    public string ToUrlEncoded(IReadOnlyDictionary<string, string?>? values = null, string? submitter = null)
    {
        var sb = new StringBuilder();
        foreach (var (name, value) in GetSubmission(values, submitter))
        {
            if (sb.Length > 0) sb.Append('&');
            AppendEncoded(sb, name);
            sb.Append('=');
            AppendEncoded(sb, value);
        }
        return sb.ToString();
    }

    /// <summary>
    /// The URL a GET form navigates to: <see cref="Action"/> with its query replaced by
    /// <see cref="ToUrlEncoded"/>. For other methods, <see cref="Action"/> itself.
    /// </summary>
    public Uri? GetRequestUri(IReadOnlyDictionary<string, string?>? values = null, string? submitter = null)
    {
        if (Action is null || Method != "get") return Action;
        var builder = new UriBuilder(Action) { Query = ToUrlEncoded(values, submitter) };
        return builder.Uri;
    }

    // application/x-www-form-urlencoded: unreserved bytes as they are, space as '+', the rest as %XX of UTF-8.
    private static void AppendEncoded(StringBuilder sb, string value)
    {
        const string Hex = "0123456789ABCDEF";
        Span<byte> bytes = stackalloc byte[4];
        Span<char> single = stackalloc char[1];
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '*' or '-' or '.' or '_')
            {
                sb.Append(c);
                continue;
            }
            if (c == ' ')
            {
                sb.Append('+');
                continue;
            }
            int count;
            if (char.IsHighSurrogate(c) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
            {
                count = Encoding.UTF8.GetBytes(value.AsSpan(i, 2), bytes);
                i++;
            }
            else
            {
                single[0] = char.IsSurrogate(c) ? '\uFFFD' : c;
                count = Encoding.UTF8.GetBytes(single, bytes);
            }
            for (int b = 0; b < count; b++)
            {
                byte v = bytes[b];
                sb.Append('%').Append(Hex[v >> 4]).Append(Hex[v & 0xF]);
            }
        }
    }

    internal static HtmlForm Read(Element form)
    {
        var document = form.OwnerDocument;
        string? action = form.GetAttribute("action")?.Trim();
        Uri? actionUrl = Document.ResolveUrlWithBase(string.IsNullOrEmpty(action) ? "" : action, document?.GetEffectiveBaseUri());

        string method = form.GetAttribute("method")?.Trim().ToLowerInvariant() switch
        {
            "post" => "post",
            "dialog" => "dialog",
            _ => "get",
        };
        string encoding = form.GetAttribute("enctype")?.Trim().ToLowerInvariant() switch
        {
            "multipart/form-data" => "multipart/form-data",
            "text/plain" => "text/plain",
            _ => "application/x-www-form-urlencoded",
        };

        var fields = ImmutableArray.CreateBuilder<FormField>();
        string? formId = form.GetAttribute("id");
        // Only walk the whole document when this form is the first element owning its id.
        bool ownsFormId = !string.IsNullOrEmpty(formId) && document is not null
            && ReferenceEquals(document.GetElementById(formId), form);
        Node scope = ownsFormId ? document! : form;
        var walker = new Node.ElementWalker(scope);
        for (var e = walker.Next(); e is not null; e = walker.Next())
        {
            if (e.Namespace != ElementNamespace.Html || e.TagName is not ("input" or "select" or "textarea" or "button")) continue;
            if (!IsOwnedBy(e, form, ownsFormId ? formId : null)) continue;
            fields.Add(FormField.Read(e));
        }
        return new HtmlForm(form, actionUrl, method, encoding, fields.DrainToImmutable());
    }

    // The form owner: the form that the form attribute names, else the nearest form ancestor.
    private static bool IsOwnedBy(Element control, Element form, string? ownedFormId)
    {
        var named = control.GetAttribute("form");
        if (named is not null) return ownedFormId is { Length: > 0 } && named == ownedFormId;
        for (var ancestor = control.Parent as Element; ancestor is not null; ancestor = ancestor.Parent as Element)
            if (ancestor.TagName == "form" && ancestor.Namespace == ElementNamespace.Html) return ReferenceEquals(ancestor, form);
        return false;
    }
}

/// <summary>What kind of control a <see cref="FormField"/> is.</summary>
public enum FormFieldKind
{
    /// <summary>A text-like input (text, email, number, date, hidden, …) or a <c>textarea</c>.</summary>
    Text,
    /// <summary>A checkbox or radio button.</summary>
    Checkable,
    /// <summary>A <c>select</c>.</summary>
    Select,
    /// <summary>A submit, image, reset or plain button.</summary>
    Button,
    /// <summary>A file input (its value is always empty).</summary>
    File,
}

/// <summary>A control of an <see cref="HtmlForm"/>, as the markup sets it up.</summary>
public sealed class FormField
{
    private FormField(Element element, string name, string type, FormFieldKind kind, string value, bool isChecked,
        bool isDisabled, bool inDatalist, bool isRequired, ImmutableArray<FormOption> options)
    {
        Element = element;
        Name = name;
        Type = type;
        Kind = kind;
        Value = value;
        IsChecked = isChecked;
        IsDisabled = isDisabled;
        InDatalist = inDatalist;
        IsRequired = isRequired;
        Options = options;
    }

    /// <summary>The control element.</summary>
    public Element Element { get; }

    /// <summary>The <c>name</c> attribute (empty when missing: such a control is never submitted).</summary>
    public string Name { get; }

    /// <summary>The control type: an input's <c>type</c> (lower case, <c>text</c> when missing or unknown), or <c>select</c>, <c>select-multiple</c>, <c>textarea</c>, <c>submit</c>/<c>button</c>/<c>reset</c> for a button.</summary>
    public string Type { get; }

    /// <summary>The kind of control.</summary>
    public FormFieldKind Kind { get; }

    /// <summary>
    /// The value as the page sets it: the <c>value</c> attribute (<c>on</c> for a checkbox or radio without
    /// one), a textarea's text, or for a select the selected option's value (empty when none).
    /// </summary>
    public string Value { get; }

    /// <summary>For a checkbox or radio: whether it has <c>checked</c>.</summary>
    public bool IsChecked { get; }

    /// <summary>Whether the control is disabled (its own attribute, or a disabled fieldset around it). Disabled controls are not submitted.</summary>
    public bool IsDisabled { get; }

    /// <summary>Whether the control has <c>required</c>.</summary>
    public bool IsRequired { get; }

    /// <summary>For a select: its options in order, with their values, labels and selection.</summary>
    public ImmutableArray<FormOption> Options { get; }

    internal bool InDatalist { get; }

    /// <summary>For a select: the values that would be submitted (see <see cref="HtmlForm.GetSubmission"/>).</summary>
    public IEnumerable<string> SelectedOptions
    {
        get
        {
            if (Kind != FormFieldKind.Select) yield break;
            if (Type == "select")
            {
                // HTML spec: in a single-choice select, the last selected option wins (even if disabled,
                // in which case it stays selected and submits nothing rather than falling back).
                for (int i = Options.Length - 1; i >= 0; i--)
                {
                    var option = Options[i];
                    if (option.IsSelected)
                    {
                        if (!option.IsDisabled) yield return option.Value;
                        yield break;
                    }
                }
                // A single-choice select with nothing selected shows, and submits, its first enabled option
                // (unless it is a list box, size > 1).
                if (!HasListBoxSize)
                {
                    foreach (var option in Options)
                    {
                        if (option.IsDisabled) continue;
                        yield return option.Value;
                        yield break;
                    }
                }
                yield break;
            }

            foreach (var option in Options)
            {
                if (!option.IsSelected || option.IsDisabled) continue;
                yield return option.Value;
            }
        }
    }

    private bool HasListBoxSize =>
        int.TryParse(Element.GetAttribute("size"), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var size) && size > 1;

    private static bool IsInsideDatalist(Element e)
    {
        for (var p = e.Parent as Element; p is not null; p = p.Parent as Element)
            if (p.Namespace == ElementNamespace.Html && p.TagName == "datalist") return true;
        return false;
    }

    internal static FormField Read(Element e)
    {
        string name = e.GetAttribute("name") ?? "";
        bool disabled = Selectors.FormState.IsDisabled(e);
        bool required = e.HasAttribute("required");
        bool inDatalist = IsInsideDatalist(e);

        switch (e.TagName)
        {
            case "textarea":
                return new FormField(e, name, "textarea", FormFieldKind.Text, e.TextContent, false, disabled, inDatalist, required, []);
            case "select":
            {
                bool multiple = e.HasAttribute("multiple");
                var options = ImmutableArray.CreateBuilder<FormOption>();
                var walker = new Node.ElementWalker(e);
                for (var o = walker.Next(); o is not null; o = walker.Next())
                {
                    if (o.TagName != "option" || o.Namespace != ElementNamespace.Html) continue;
                    string label = TextNormalizer.Normalize(o.TextContent);
                    string value = o.GetAttribute("value") ?? label;
                    bool optionDisabled = o.HasAttribute("disabled") || o.Parent is Element { TagName: "optgroup" } g && g.HasAttribute("disabled");
                    options.Add(new FormOption(value, o.GetAttribute("label") ?? label, o.HasAttribute("selected"), optionDisabled));
                }
                var field = new FormField(e, name, multiple ? "select-multiple" : "select", FormFieldKind.Select, "", false,
                    disabled, inDatalist, required, options.DrainToImmutable());
                return field.WithValue(field.SelectedOptions.FirstOrDefault() ?? "");
            }
            case "button":
            {
                string type = e.GetAttribute("type")?.Trim().ToLowerInvariant() switch
                {
                    "button" => "button",
                    "reset" => "reset",
                    _ => "submit",
                };
                return new FormField(e, name, type, FormFieldKind.Button, e.GetAttribute("value") ?? "", false, disabled, inDatalist, required, []);
            }
            default:
            {
                string type = InputType(e);
                var kind = type switch
                {
                    "checkbox" or "radio" => FormFieldKind.Checkable,
                    "submit" or "image" or "reset" or "button" => FormFieldKind.Button,
                    "file" => FormFieldKind.File,
                    _ => FormFieldKind.Text,
                };
                string value = kind == FormFieldKind.File ? "" : e.GetAttribute("value") ?? (kind == FormFieldKind.Checkable ? "on" : "");
                if (kind == FormFieldKind.Text && type is not ("hidden" or "password")) value = value.Replace("\r", "").Replace("\n", "");
                return new FormField(e, name, type, kind, value, kind == FormFieldKind.Checkable && e.HasAttribute("checked"),
                    disabled, inDatalist, required, []);
            }
        }
    }

    private FormField WithValue(string value) =>
        new(Element, Name, Type, Kind, value, IsChecked, IsDisabled, InDatalist, IsRequired, Options);

    private static string InputType(Element input)
    {
        var type = input.GetAttribute("type")?.Trim().ToLowerInvariant();
        return type is "button" or "checkbox" or "color" or "date" or "datetime-local" or "email" or "file" or "hidden"
            or "image" or "month" or "number" or "password" or "radio" or "range" or "reset" or "search" or "submit"
            or "tel" or "text" or "time" or "url" or "week"
            ? type
            : "text";
    }
}

/// <summary>An option of a select field.</summary>
/// <param name="Value">The <c>value</c> attribute, else the option's text.</param>
/// <param name="Label">The <c>label</c> attribute, else the option's text.</param>
/// <param name="IsSelected">Whether the option has <c>selected</c>.</param>
/// <param name="IsDisabled">Whether the option, or its optgroup, is disabled.</param>
public sealed record FormOption(string Value, string Label, bool IsSelected, bool IsDisabled);
