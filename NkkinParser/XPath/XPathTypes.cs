using System.Collections.Immutable;
using System.Globalization;

namespace NkkinParser.XPath;

/// <summary>Thrown when an XPath expression is malformed or cannot be evaluated (an unknown function or variable, a wrong argument count).</summary>
public sealed class XPathException : FormatException
{
    /// <summary>Creates the exception.</summary>
    public XPathException(string message) : base(message) { }

    /// <summary>Creates the exception with an inner exception.</summary>
    public XPathException(string message, Exception? innerException) : base(message, innerException) { }
}

/// <summary>The four XPath 1.0 value types.</summary>
public enum XPathValueKind : byte
{
    /// <summary>A set of nodes, in document order.</summary>
    NodeSet,
    /// <summary>A string.</summary>
    String,
    /// <summary>A double-precision number.</summary>
    Number,
    /// <summary>A boolean.</summary>
    Boolean
}

/// <summary>
/// One node of an XPath node-set. The DOM has no attribute nodes, so an attribute is reported as its
/// owner element plus the attribute name (<see cref="IsAttribute"/>).
/// </summary>
public readonly struct XPathItem : IEquatable<XPathItem>
{
    private readonly int _attributeIndex;

    internal XPathItem(Node node, int attributeIndex)
    {
        Node = node;
        _attributeIndex = attributeIndex;
    }

    /// <summary>The node, or for an attribute the element that carries it.</summary>
    public Node Node { get; }

    /// <summary>True when this item is an attribute of <see cref="Node"/>.</summary>
    public bool IsAttribute => _attributeIndex >= 0;

    /// <summary>The element's tag name, the attribute name, or an empty string for text, comments and the root.</summary>
    public string Name => IsAttribute
        ? ((Element)Node).Attributes.GetNameAt(_attributeIndex)
        : Node is Element element ? element.TagName : string.Empty;

    /// <summary>The XPath string-value: the attribute value, the text of a text or comment node, or the concatenated descendant text of an element.</summary>
    public string Value => XPathNodes.StringValue(new XNode(Node, _attributeIndex));

    internal int AttributeIndex => _attributeIndex;

    /// <inheritdoc />
    public bool Equals(XPathItem other) => ReferenceEquals(Node, other.Node) && _attributeIndex == other._attributeIndex;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is XPathItem other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Node, _attributeIndex);

    /// <summary>True when both items are the same node (and attribute).</summary>
    public static bool operator ==(XPathItem left, XPathItem right) => left.Equals(right);

    /// <summary>True when the items differ.</summary>
    public static bool operator !=(XPathItem left, XPathItem right) => !left.Equals(right);

    /// <inheritdoc />
    public override string ToString() => IsAttribute ? $"@{Name}=\"{Value}\"" : Node.ToString() ?? string.Empty;
}

/// <summary>The result of evaluating an XPath expression: a node-set, a string, a number or a boolean.</summary>
public readonly struct XPathValue
{
    private readonly ImmutableArray<XPathItem> _items;
    private readonly string? _string;
    private readonly double _number;

    internal XPathValue(XPathValueKind kind, ImmutableArray<XPathItem> items, string? text, double number)
    {
        Kind = kind;
        _items = items;
        _string = text;
        _number = number;
    }

    /// <summary>Which of the four types this value is.</summary>
    public XPathValueKind Kind { get; }

    /// <summary>The nodes of a node-set in document order (empty for other kinds).</summary>
    public ImmutableArray<XPathItem> Items => _items.IsDefault ? ImmutableArray<XPathItem>.Empty : _items;

    /// <summary>The value converted to a string with the XPath <c>string()</c> rules.</summary>
    public string AsString() => Kind switch
    {
        XPathValueKind.String => _string!,
        XPathValueKind.Number => XPathConvert.NumberToString(_number),
        XPathValueKind.Boolean => _number != 0 ? "true" : "false",
        _ => Items.IsEmpty ? string.Empty : Items[0].Value,
    };

    /// <summary>The value converted to a number with the XPath <c>number()</c> rules.</summary>
    public double AsNumber() => Kind switch
    {
        XPathValueKind.Number => _number,
        XPathValueKind.Boolean => _number,
        _ => XPathConvert.StringToNumber(AsString()),
    };

    /// <summary>The value converted to a boolean with the XPath <c>boolean()</c> rules.</summary>
    public bool AsBoolean() => Kind switch
    {
        XPathValueKind.Boolean => _number != 0,
        XPathValueKind.Number => _number != 0 && !double.IsNaN(_number),
        XPathValueKind.String => _string!.Length > 0,
        _ => !Items.IsEmpty,
    };

    /// <inheritdoc />
    public override string ToString() => Kind == XPathValueKind.NodeSet
        ? $"node-set ({Items.Length})"
        : AsString();
}

internal static class XPathConvert
{
    // XPath 1.0 number -> string: no exponent, integers without a decimal point, NaN/Infinity spelled out.
    public static string NumberToString(double value)
    {
        if (double.IsNaN(value)) return "NaN";
        if (double.IsPositiveInfinity(value)) return "Infinity";
        if (double.IsNegativeInfinity(value)) return "-Infinity";
        if (value == 0) return "0";
        if (Math.Floor(value) == value && Math.Abs(value) < 1e15)
            return ((long)value).ToString(CultureInfo.InvariantCulture);

        string text = value.ToString("R", CultureInfo.InvariantCulture);
        if (text.Contains('E'))
        {
            return ExpandScientific(text);
        }
        return text;
    }

    private static string ExpandScientific(string text)
    {
        int e = text.IndexOf('E');
        if (e < 0) return text;
        bool neg = text[0] == '-';
        ReadOnlySpan<char> mantissa = text.AsSpan(neg ? 1 : 0, e - (neg ? 1 : 0));
        int exp = int.Parse(text.AsSpan(e + 1), CultureInfo.InvariantCulture);

        int dot = mantissa.IndexOf('.');
        string digits = dot < 0 ? mantissa.ToString() : string.Concat(mantissa[..dot], mantissa[(dot + 1)..]);
        int intDigits = dot < 0 ? mantissa.Length : dot;
        int newPoint = intDigits + exp;

        var sb = new System.Text.StringBuilder(digits.Length + Math.Abs(exp) + 4);
        if (neg) sb.Append('-');
        if (newPoint <= 0)
        {
            sb.Append("0.");
            sb.Append('0', -newPoint);
            sb.Append(digits);
        }
        else if (newPoint >= digits.Length)
        {
            sb.Append(digits);
            sb.Append('0', newPoint - digits.Length);
        }
        else
        {
            sb.Append(digits, 0, newPoint);
            sb.Append('.');
            sb.Append(digits, newPoint, digits.Length - newPoint);
        }
        return sb.ToString();
    }

    // XPath 1.0 string -> number: optional whitespace, optional '-', digits with an optional '.', whitespace.
    public static double StringToNumber(ReadOnlySpan<char> text)
    {
        text = text.Trim(" \t\r\n");
        if (text.IsEmpty) return double.NaN;
        int i = text[0] == '-' ? 1 : 0;
        bool digits = false, dot = false;
        for (int j = i; j < text.Length; j++)
        {
            char c = text[j];
            if (c is >= '0' and <= '9') digits = true;
            else if (c == '.' && !dot) dot = true;
            else return double.NaN;
        }
        if (!digits) return double.NaN;
        return double.Parse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
    }
}
