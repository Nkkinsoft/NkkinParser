using System.Collections.Immutable;
using System.Globalization;

namespace NkkinParser.XPath;

// A value while an expression is being evaluated. Node-sets are kept sorted in document order and
// without duplicates.
internal readonly struct XValue
{
    public readonly XPathValueKind Kind;
    public readonly double Num;
    public readonly string? Str;
    public readonly List<XNode>? Nodes;

    private XValue(XPathValueKind kind, double num, string? str, List<XNode>? nodes)
    {
        Kind = kind;
        Num = num;
        Str = str;
        Nodes = nodes;
    }

    public static readonly XValue True = new(XPathValueKind.Boolean, 1, null, null);
    public static readonly XValue False = new(XPathValueKind.Boolean, 0, null, null);
    public static readonly XValue EmptyString = new(XPathValueKind.String, 0, string.Empty, null);

    public static XValue Number(double value) => new(XPathValueKind.Number, value, null, null);
    public static XValue String(string value) => value.Length == 0 ? EmptyString : new(XPathValueKind.String, 0, value, null);
    public static XValue Boolean(bool value) => value ? True : False;
    public static XValue Set(List<XNode> nodes) => new(XPathValueKind.NodeSet, 0, null, nodes);

    public string AsString() => Kind switch
    {
        XPathValueKind.String => Str!,
        XPathValueKind.Number => XPathConvert.NumberToString(Num),
        XPathValueKind.Boolean => Num != 0 ? "true" : "false",
        _ => Nodes!.Count == 0 ? string.Empty : XPathNodes.StringValue(Nodes[0]),
    };

    public double AsNumber() => Kind switch
    {
        XPathValueKind.Number or XPathValueKind.Boolean => Num,
        _ => XPathConvert.StringToNumber(AsString()),
    };

    public bool AsBoolean() => Kind switch
    {
        XPathValueKind.Boolean => Num != 0,
        XPathValueKind.Number => Num != 0 && !double.IsNaN(Num),
        XPathValueKind.String => Str!.Length > 0,
        _ => Nodes!.Count > 0,
    };

    public List<XNode> AsNodeSet(string what) =>
        Kind == XPathValueKind.NodeSet ? Nodes! : throw new XPathException($"{what} needs a node-set, but the expression returns a {Kind.ToString().ToLowerInvariant()}.");

    public XPathValue ToPublic()
    {
        if (Kind != XPathValueKind.NodeSet) return new XPathValue(Kind, default, Str, Num);
        var builder = ImmutableArray.CreateBuilder<XPathItem>(Nodes!.Count);
        foreach (var node in Nodes) builder.Add(node.ToItem());
        return new XPathValue(Kind, builder.MoveToImmutable(), null, 0);
    }
}

internal readonly struct XContext(XNode node, int position, int size, XPathEvaluation evaluation)
{
    public readonly XNode Node = node;
    public readonly int Position = position;
    public readonly int Size = size;
    public readonly XPathEvaluation Evaluation = evaluation;
}

// State for one evaluation: the variable values (lazily converted and cached per evaluation).
internal sealed class XPathEvaluation(IReadOnlyDictionary<string, object?>? variables)
{
    private Dictionary<string, XValue>? _cache;

    public XValue GetVariable(string name)
    {
        if (_cache is not null && _cache.TryGetValue(name, out var cached)) return cached;
        if (variables is null || !variables.TryGetValue(name, out var value))
            throw new XPathException($"The variable ${name} has no value.");
        var resolved = value switch
        {
            null => XValue.EmptyString,
            string s => XValue.String(s),
            char ch => XValue.String(ch.ToString()),
            bool b => XValue.Boolean(b),
            DateTime dt => XValue.String(dt.ToString("O", CultureInfo.InvariantCulture)),
            DateTimeOffset dto => XValue.String(dto.ToString("O", CultureInfo.InvariantCulture)),
            XPathValue v => FromPublic(v),
            Node n => XValue.Set([new XNode(n)]),
            XPathItem item => XValue.Set([new XNode(item.Node, item.AttributeIndex)]),
            IEnumerable<Node> nodes => SetFrom(nodes.Select(n => new XNode(n))),
            IEnumerable<XPathItem> items => SetFrom(items.Select(i => new XNode(i.Node, i.AttributeIndex))),
            sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal =>
                XValue.Number(Convert.ToDouble(value, CultureInfo.InvariantCulture)),
            _ => XValue.String(value.ToString() ?? string.Empty),
        };
        (_cache ??= new Dictionary<string, XValue>(StringComparer.Ordinal))[name] = resolved;
        return resolved;
    }

    private XValue FromPublic(XPathValue value) => value.Kind switch
    {
        XPathValueKind.NodeSet => SetFrom(value.Items.Select(i => new XNode(i.Node, i.AttributeIndex))),
        XPathValueKind.String => XValue.String(value.AsString()),
        XPathValueKind.Number => XValue.Number(value.AsNumber()),
        _ => XValue.Boolean(value.AsBoolean()),
    };

    private XValue SetFrom(IEnumerable<XNode> nodes)
    {
        var list = nodes.ToList();
        XPathNodes.SortAndDedupe(list);
        return XValue.Set(list);
    }
}

internal abstract class XExpr
{
    public abstract XValue Eval(in XContext context);

    // Boolean contexts (predicates, and/or, not()) can often answer without building a node-set.
    public virtual bool EvalBoolean(in XContext context) => Eval(context).AsBoolean();

    // The result type when it is known without evaluating; null when it depends on a variable.
    public virtual XPathValueKind? StaticKind => null;

    // True when the value depends on the context position or size (position(), last()).
    public virtual bool DependsOnPosition => false;

    // A predicate is positional when it may evaluate to a number (compared with the position) or uses position()/last().
    public bool IsPositionalPredicate => StaticKind is not (XPathValueKind.Boolean or XPathValueKind.String or XPathValueKind.NodeSet) || DependsOnPosition;
}

internal sealed class XLiteral(string value) : XExpr
{
    private readonly XValue _value = XValue.String(value);
    public string Value { get; } = value;
    public override XValue Eval(in XContext context) => _value;
    public override XPathValueKind? StaticKind => XPathValueKind.String;
}

internal sealed class XNumber(double value) : XExpr
{
    public double Value { get; } = value;
    public override XValue Eval(in XContext context) => XValue.Number(Value);
    public override XPathValueKind? StaticKind => XPathValueKind.Number;
}

internal sealed class XVariable(string name) : XExpr
{
    public override XValue Eval(in XContext context) => context.Evaluation.GetVariable(name);
}

internal sealed class XNegate(XExpr operand) : XExpr
{
    public override XValue Eval(in XContext context) => XValue.Number(-operand.Eval(context).AsNumber());
    public override XPathValueKind? StaticKind => XPathValueKind.Number;
    public override bool DependsOnPosition => operand.DependsOnPosition;
}

internal enum XOp : byte { Or, And, Eq, Neq, Lt, Lte, Gt, Gte, Add, Sub, Mul, Div, Mod }

internal sealed class XBinary(XOp op, XExpr left, XExpr right) : XExpr
{
    public override XPathValueKind? StaticKind => op switch
    {
        XOp.Add or XOp.Sub or XOp.Mul or XOp.Div or XOp.Mod => XPathValueKind.Number,
        _ => XPathValueKind.Boolean,
    };

    public override bool DependsOnPosition => left.DependsOnPosition || right.DependsOnPosition;

    public override XValue Eval(in XContext context)
    {
        switch (op)
        {
            case XOp.Or:
                return left.EvalBoolean(context) || right.EvalBoolean(context) ? XValue.True : XValue.False;
            case XOp.And:
                return left.EvalBoolean(context) && right.EvalBoolean(context) ? XValue.True : XValue.False;
            case XOp.Add: return XValue.Number(left.Eval(context).AsNumber() + right.Eval(context).AsNumber());
            case XOp.Sub: return XValue.Number(left.Eval(context).AsNumber() - right.Eval(context).AsNumber());
            case XOp.Mul: return XValue.Number(left.Eval(context).AsNumber() * right.Eval(context).AsNumber());
            case XOp.Div: return XValue.Number(left.Eval(context).AsNumber() / right.Eval(context).AsNumber());
            case XOp.Mod: return XValue.Number(Mod(left.Eval(context).AsNumber(), right.Eval(context).AsNumber()));
            default:
                // @name = 'value' and friends: read the attribute in place instead of building a node-set.
                if (_leftAttribute is not null)
                {
                    if (!XFast.TryAttribute(context, _leftAttribute, out var value)) return XValue.False;
                    return XValue.Boolean(CompareSpan(op, value, right.Eval(context)));
                }
                if (_rightAttribute is not null)
                {
                    if (!XFast.TryAttribute(context, _rightAttribute, out var value)) return XValue.False;
                    return XValue.Boolean(CompareSpan(Swap(op), value, left.Eval(context)));
                }
                return XValue.Boolean(Compare(op, left.Eval(context), right.Eval(context)));
        }
    }

    public override bool EvalBoolean(in XContext context) =>
        op <= XOp.Gte ? Eval(context).Num != 0 : Eval(context).AsBoolean();

    private readonly string? _leftAttribute = op >= XOp.Eq && op <= XOp.Gte && IsAtomic(right) ? XFast.AttributeName(left) : null;
    private readonly string? _rightAttribute = op >= XOp.Eq && op <= XOp.Gte && IsAtomic(left) ? XFast.AttributeName(right) : null;

    private static bool IsAtomic(XExpr e) => e.StaticKind is XPathValueKind.String or XPathValueKind.Number;

    // One attribute node compared with a string or number (the other operand is never a boolean here).
    private static bool CompareSpan(XOp op, ReadOnlySpan<char> value, XValue other)
    {
        if (other.Kind == XPathValueKind.Number) return CompareNumbers(op, XPathConvert.StringToNumber(value), other.Num);
        if (op is XOp.Eq or XOp.Neq) return (op == XOp.Eq) == value.SequenceEqual(other.AsString());
        return CompareNumbers(op, XPathConvert.StringToNumber(value), other.AsNumber());
    }

    // XPath mod truncates like C#'s % on doubles (the result has the sign of the dividend).
    private static double Mod(double a, double b) => a % b;

    internal static bool Compare(XOp op, XValue a, XValue b)
    {
        bool aSet = a.Kind == XPathValueKind.NodeSet, bSet = b.Kind == XPathValueKind.NodeSet;
        if (aSet && bSet)
        {
            if (op is XOp.Eq or XOp.Neq)
            {
                if (a.Nodes!.Count == 0 || b.Nodes!.Count == 0) return false;
                var strings = new HashSet<string>(StringComparer.Ordinal);
                foreach (var n in b.Nodes!) strings.Add(XPathNodes.StringValue(n));
                foreach (var n in a.Nodes!)
                {
                    string s = XPathNodes.StringValue(n);
                    if (op == XOp.Eq ? strings.Contains(s) : (strings.Count > 1 || !strings.Contains(s))) return true;
                }
                return false;
            }
            if (a.Nodes!.Count == 0 || b.Nodes!.Count == 0) return false;
            double aMin = double.PositiveInfinity, aMax = double.NegativeInfinity;
            bool aAny = false;
            foreach (var x in a.Nodes!)
            {
                double dx = XPathConvert.StringToNumber(XPathNodes.StringValue(x));
                if (double.IsNaN(dx)) continue;
                if (!aAny || dx < aMin) aMin = dx;
                if (!aAny || dx > aMax) aMax = dx;
                aAny = true;
            }
            if (!aAny) return false;

            double bMin = double.PositiveInfinity, bMax = double.NegativeInfinity;
            bool bAny = false;
            foreach (var y in b.Nodes!)
            {
                double dy = XPathConvert.StringToNumber(XPathNodes.StringValue(y));
                if (double.IsNaN(dy)) continue;
                if (!bAny || dy < bMin) bMin = dy;
                if (!bAny || dy > bMax) bMax = dy;
                bAny = true;
            }
            if (!bAny) return false;

            return op switch
            {
                XOp.Lt => aMin < bMax,
                XOp.Lte => aMin <= bMax,
                XOp.Gt => aMax > bMin,
                XOp.Gte => aMax >= bMin,
                _ => false,
            };
        }
        if (aSet || bSet)
        {
            var set = aSet ? a : b;
            var other = aSet ? b : a;
            // Keep the operand order for relational operators: swap the operator when the set is on the right.
            var effective = aSet ? op : Swap(op);
            if (other.Kind == XPathValueKind.Boolean)
                return CompareAtoms(effective, XValue.Boolean(set.AsBoolean()), other);
            foreach (var n in set.Nodes!)
            {
                string s = XPathNodes.StringValue(n);
                bool hit = other.Kind == XPathValueKind.Number
                    ? CompareNumbers(effective, XPathConvert.StringToNumber(s), other.Num)
                    : effective is XOp.Eq or XOp.Neq
                        ? (effective == XOp.Eq) == string.Equals(s, other.Str, StringComparison.Ordinal)
                        : CompareNumbers(effective, XPathConvert.StringToNumber(s), other.AsNumber());
                if (hit) return true;
            }
            return false;
        }
        return CompareAtoms(op, a, b);
    }

    private static XOp Swap(XOp op) => op switch
    {
        XOp.Lt => XOp.Gt,
        XOp.Lte => XOp.Gte,
        XOp.Gt => XOp.Lt,
        XOp.Gte => XOp.Lte,
        _ => op,
    };

    private static bool CompareAtoms(XOp op, XValue a, XValue b)
    {
        if (op is XOp.Eq or XOp.Neq)
        {
            bool equal;
            if (a.Kind == XPathValueKind.Boolean || b.Kind == XPathValueKind.Boolean) equal = a.AsBoolean() == b.AsBoolean();
            else if (a.Kind == XPathValueKind.Number || b.Kind == XPathValueKind.Number) equal = a.AsNumber() == b.AsNumber();
            else equal = string.Equals(a.AsString(), b.AsString(), StringComparison.Ordinal);
            return op == XOp.Eq ? equal : !equal;
        }
        return CompareNumbers(op, a.AsNumber(), b.AsNumber());
    }

    private static bool CompareNumbers(XOp op, double x, double y) => op switch
    {
        XOp.Eq => x == y,
        XOp.Neq => x != y,
        XOp.Lt => x < y,
        XOp.Lte => x <= y,
        XOp.Gt => x > y,
        _ => x >= y,
    };
}

internal sealed class XUnion(XExpr[] parts) : XExpr
{
    public override XPathValueKind? StaticKind => XPathValueKind.NodeSet;
    public override bool DependsOnPosition => parts.Any(p => p.DependsOnPosition);

    private static List<XNode> Merge(List<XNode> a, List<XNode> b)
    {
        if (a.Count == 0) return b;
        if (b.Count == 0) return a;
        if (a.Count + b.Count > 32)
        {
            // Comparing siblings by path is linear in their distance; one ordering walk is cheaper.
            var all = new List<XNode>(a.Count + b.Count);
            all.AddRange(a);
            all.AddRange(b);
            XPathNodes.SortAndDedupe(all);
            return all;
        }
        var merged = new List<XNode>(a.Count + b.Count);
        int i = 0, j = 0;
        while (i < a.Count && j < b.Count)
        {
            int c = XPathNodes.CompareByPath(a[i], b[j]);
            if (c < 0) merged.Add(a[i++]);
            else if (c > 0) merged.Add(b[j++]);
            else { merged.Add(a[i++]); j++; }
        }
        while (i < a.Count) merged.Add(a[i++]);
        while (j < b.Count) merged.Add(b[j++]);
        return merged;
    }

    public override XValue Eval(in XContext context)
    {
        if (parts.Length == 1)
            return XValue.Set(parts[0].Eval(context).AsNodeSet("The | operator"));

        if (parts.Length == 2)
        {
            var left = parts[0].Eval(context).AsNodeSet("The | operator");
            var right = parts[1].Eval(context).AsNodeSet("The | operator");
            return XValue.Set(Merge(left, right));
        }

        // For 3+ branches, collect branch lists first so large unions pay for one ordering walk
        // instead of up to K - 1 full-document SortAndDedupe passes.
        var lists = new List<XNode>[parts.Length];
        int total = 0;
        int nonEmpty = 0;
        List<XNode>? only = null;
        for (int i = 0; i < parts.Length; i++)
        {
            var nodes = parts[i].Eval(context).AsNodeSet("The | operator");
            lists[i] = nodes;
            if (nodes.Count > 0)
            {
                total += nodes.Count;
                nonEmpty++;
                only = nodes;
            }
        }
        if (nonEmpty == 0) return XValue.Set([]);
        if (nonEmpty == 1) return XValue.Set(only!);

        if (total > 32)
        {
            var all = new List<XNode>(total);
            for (int i = 0; i < lists.Length; i++) all.AddRange(lists[i]);
            XPathNodes.SortAndDedupe(all);
            return XValue.Set(all);
        }

        List<XNode>? result = null;
        for (int i = 0; i < lists.Length; i++)
            result = result is null ? lists[i] : Merge(result, lists[i]);
        return XValue.Set(result!);
    }
}

internal sealed class XStep(XAxis axis, XNodeTest test, XExpr[] predicates)
{
    public readonly XAxis Axis = axis;
    public readonly XNodeTest Test = test;
    public readonly XExpr[] Predicates = predicates;
    public readonly bool HasPositionalPredicate = predicates.Any(p => p.IsPositionalPredicate);

    public List<XNode> Apply(List<XNode> input, XPathEvaluation evaluation)
    {
        var output = new List<XNode>();
        if (input.Count == 0) return output;

        bool reverse = XPathNodes.IsReverse(Axis);
        bool descendantAxis = Axis is XAxis.Descendant or XAxis.DescendantOrSelf;
        // Results come out sorted when there is one context, or when the contexts (sorted) are not
        // nested and the axis stays inside each context's subtree.
        bool sorted = input.Count == 1 || Axis is XAxis.Child or XAxis.Attribute or XAxis.Self || descendantAxis;
        List<XNode>? scratch = Predicates.Length > 0 || reverse ? new List<XNode>() : null;
        Node? top = null;

        foreach (var context in input)
        {
            if (input.Count > 1 && sorted)
            {
                if (context.IsAttribute) sorted = false;
                else if (top is not null && XPathNodes.IsDescendantOf(context.Node, top))
                {
                    // Nested context: a descendant walk without positional predicates already covered it,
                    // UNLESS the nested context is a <template> (or inside one under `top`), because
                    // CollectDescendants(top) stops at inert <template> boundaries.
                    if (descendantAxis && !HasPositionalPredicate && !CrossesTemplate(context.Node, top)) continue;
                    sorted = false;
                }
                else top = context.Node;
            }

            if (scratch is null)
            {
                XPathNodes.Collect(context, Axis, Test, output);
                continue;
            }

            scratch.Clear();
            XPathNodes.Collect(context, Axis, Test, scratch);
            if (Predicates.Length > 0) ApplyPredicates(scratch, Predicates, evaluation);
            if (reverse)
                for (int i = scratch.Count - 1; i >= 0; i--) output.Add(scratch[i]);
            else
                output.AddRange(scratch);
        }

        if (!sorted) XPathNodes.SortAndDedupe(output);
        return output;
    }

    private static bool CrossesTemplate(Node node, Node ancestor)
    {
        for (Node? n = node; n is not null && !ReferenceEquals(n, ancestor); n = n.Parent)
            if (n is Element { IsTemplate: true }) return true;
        return false;
    }

    // Filters nodes (in axis order) through each predicate in turn.
    public static void ApplyPredicates(List<XNode> nodes, XExpr[] predicates, XPathEvaluation evaluation)
    {
        foreach (var predicate in predicates)
        {
            if (nodes.Count == 0) return;
            if (predicate is XNumber number)
            {
                double k = number.Value;
                if (k >= 1 && k <= nodes.Count && Math.Floor(k) == k)
                {
                    var keep = nodes[(int)k - 1];
                    nodes.Clear();
                    nodes.Add(keep);
                }
                else nodes.Clear();
                continue;
            }

            int size = nodes.Count, write = 0;
            bool positional = predicate.IsPositionalPredicate;
            for (int i = 0; i < size; i++)
            {
                var context = new XContext(nodes[i], i + 1, size, evaluation);
                bool keep;
                if (!positional) keep = predicate.EvalBoolean(context);
                else
                {
                    var value = predicate.Eval(context);
                    keep = value.Kind == XPathValueKind.Number ? value.Num == i + 1 : value.AsBoolean();
                }
                if (keep) nodes[write++] = nodes[i];
            }
            nodes.RemoveRange(write, size - write);
        }
    }

    public override string ToString() => $"{Axis}::{Test}" + string.Concat(Predicates.Select(_ => "[...]"));
}

// A location path, optionally starting from a filter expression ($nodes/a, (//a)[1]/b) or the root (/a).
internal sealed class XPath(XExpr? start, bool absolute, XStep[] steps) : XExpr
{
    public XExpr? Start { get; } = start;
    public bool Absolute { get; } = absolute;
    public XStep[] Steps { get; } = steps;

    public override XPathValueKind? StaticKind => XPathValueKind.NodeSet;
    public override bool DependsOnPosition => Start?.DependsOnPosition ?? false;

    // Set for a bare relative @name step: the fast paths read the attribute directly.
    public string? AttributeName { get; } =
        !absolute && start is null && steps.Length == 1 && steps[0].Axis == XAxis.Attribute
        && steps[0].Test.Kind == XTestKind.Name && steps[0].Predicates.Length == 0
            ? steps[0].Test.QualifiedName : null;

    public override bool EvalBoolean(in XContext context)
    {
        if (AttributeName is not null) return XFast.TryAttribute(context, AttributeName, out _);
        // One step without predicates (a, *, text(), .//a): stop at the first hit.
        if (!Absolute && Start is null && Steps.Length == 1 && Steps[0].Predicates.Length == 0 && !context.Node.IsAttribute)
        {
            var step = Steps[0];
            var node = context.Node.Node;
            switch (step.Axis)
            {
                case XAxis.Child:
                    for (var c = node.FirstChild; c != null; c = c.NextSibling)
                        if (step.Test.Matches(c, false)) return true;
                    return false;
                case XAxis.Parent:
                    return node.Parent is { } p && step.Test.Matches(p, false);
            }
        }
        return Eval(context).AsBoolean();
    }

    public override XValue Eval(in XContext context)
    {
        List<XNode> nodes;
        if (Absolute) nodes = [new XNode(XPathNodes.Root(context.Node.Node))];
        else if (Start is not null)
        {
            var value = Start.Eval(context).AsNodeSet("A path step");
            nodes = Steps.Length == 0 ? value : new List<XNode>(value);
        }
        else nodes = [context.Node];

        foreach (var step in Steps) nodes = step.Apply(nodes, context.Evaluation);
        return XValue.Set(nodes);
    }
}

// A primary expression with predicates: (//a)[1], $set[@x].
internal sealed class XFilter(XExpr primary, XExpr[] predicates) : XExpr
{
    public override XPathValueKind? StaticKind => XPathValueKind.NodeSet;
    public override bool DependsOnPosition => primary.DependsOnPosition;

    public override XValue Eval(in XContext context)
    {
        var nodes = new List<XNode>(primary.Eval(context).AsNodeSet("A predicate"));
        XStep.ApplyPredicates(nodes, predicates, context.Evaluation);
        return XValue.Set(nodes);
    }
}

internal static class XFast
{
    public static string? AttributeName(XExpr expression) => expression is XPath path ? path.AttributeName : null;

    public static bool TryAttribute(in XContext context, string name, out ReadOnlySpan<char> value)
    {
        if (!context.Node.IsAttribute && context.Node.Node is Element element)
            return element.ReadAttributes.TryGetSpan(name, out value);
        value = default;
        return false;
    }
}
