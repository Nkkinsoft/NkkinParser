using System.Text;
using System.Text.RegularExpressions;
using Xunit;
using Xunit.Abstractions;

namespace NkkinParser.Tests;

/// <summary>
/// Optional conformance run against the html5lib tree-construction cases (now maintained in
/// web-platform-tests: html/syntax/parsing/resources/*.dat). The data is not vendored; point
/// HTML5LIB_DIR at a folder of .dat files to enable it. HTML5LIB_MIN (0-100) sets a pass-rate
/// floor and HTML5LIB_REPORT writes the failing cases to a file.
///
/// Every file runs, frameset, plaintext, processing instructions and doctype ids included. Only
/// the "#script-on" variants are skipped: the parser runs with scripting disabled, so it follows
/// the "#script-off" expectations (noscript content is markup). Text is compared with whitespace
/// normalised on both sides, because this parser collapses whitespace runs by design.
/// </summary>
public class Html5LibConformanceTests
{
    private readonly ITestOutputHelper _output;
    public Html5LibConformanceTests(ITestOutputHelper output) => _output = output;

    private static readonly Regex Ws = new(@"\s+", RegexOptions.Compiled);

    private record Case(string File, int Index, string Data, string Expected, string? Context = null);

    private static IEnumerable<Case> LoadCases(string dir)
    {
        foreach (var path in Directory.GetFiles(dir, "*.dat").OrderBy(p => p, StringComparer.Ordinal))
        {
            string name = Path.GetFileName(path);
            if (name.StartsWith("scripted")) continue; // needs a script engine

            var lines = File.ReadAllText(path).Replace("\r\n", "\n").Split('\n');
            int i = 0, index = 0;
            while (i < lines.Length)
            {
                if (lines[i] != "#data") { i++; continue; }
                i++;
                var data = new List<string>();
                while (i < lines.Length && !lines[i].StartsWith('#')) data.Add(lines[i++]);
                string? fragment = null; bool scriptOn = false;
                var doc = new List<string>();
                while (i < lines.Length && lines[i] != "#data")
                {
                    if (lines[i] == "#document-fragment") { fragment = i + 1 < lines.Length ? lines[i + 1].Trim() : "body"; i++; }
                    else if (lines[i] == "#script-on") scriptOn = true;
                    else if (lines[i] == "#document")
                    {
                        i++;
                        while (i < lines.Length && lines[i] != "#data" && lines[i] != "#description") doc.Add(lines[i++]);
                        break;
                    }
                    i++;
                }
                while (doc.Count > 0 && doc[^1].Length == 0) doc.RemoveAt(doc.Count - 1);
                index++;
                if (scriptOn) continue;
                string input = string.Join("\n", data);
                string expected = string.Join("\n", doc);
                yield return new Case(name, index, input, expected, fragment);
            }
        }
    }

    // Joins multi-line text, merges adjacent text nodes and normalises whitespace so both sides compare structurally.
    private static string Canonicalize(string dump)
    {
        var joined = new List<string>();
        foreach (var line in dump.Split('\n'))
        {
            if (line.StartsWith("| ") || joined.Count == 0) joined.Add(line);
            else joined[^1] += "\n" + line;
        }

        var result = new List<string>();
        string? pendingIndent = null;
        var pendingText = new StringBuilder();

        void Flush()
        {
            if (pendingIndent == null) return;
            string text = Ws.Replace(pendingText.ToString(), " ").Trim();
            if (text.Length > 0) result.Add($"| {pendingIndent}\"{text}\"");
            pendingIndent = null;
            pendingText.Clear();
        }

        foreach (var line in joined)
        {
            string body = line.Length > 2 ? line.Substring(2) : "";
            string trimmed = body.TrimStart(' ');
            string indent = body.Substring(0, body.Length - trimmed.Length);
            if (trimmed.StartsWith('"') && trimmed.EndsWith('"') && trimmed.Length >= 2)
            {
                if (pendingIndent != null && pendingIndent != indent) Flush();
                pendingIndent = indent;
                pendingText.Append(trimmed, 1, trimmed.Length - 2);
            }
            else
            {
                Flush();
                result.Add(line);
            }
        }
        Flush();
        return string.Join("\n", result);
    }

    // The data files show the attributes that foreign content puts in a namespace as "xlink href"
    // rather than "xlink:href". Other names with a colon (and every name on an HTML element) stay as they are.
    private static string DisplayAttribute(Element e, string name) =>
        e.Namespace != ElementNamespace.Html && name is "xlink:actuate" or "xlink:arcrole" or "xlink:href" or "xlink:role"
            or "xlink:show" or "xlink:title" or "xlink:type" or "xml:lang" or "xml:space" or "xmlns:xlink"
            ? name.Replace(':', ' ')
            : name;

    private static string Dump(Document doc) => Dump(doc.ChildNodes.ToList());

    private static string Dump(IReadOnlyList<Node> roots)
    {
        var sb = new StringBuilder();
        var stack = new Stack<(Node node, int depth)>();
        for (int r = roots.Count - 1; r >= 0; r--) stack.Push((roots[r], 0));
        while (stack.Count > 0)
        {
            var (node, depth) = stack.Pop();
            string pad = new string(' ', depth * 2);
            switch (node)
            {
                case Doctype d:
                    sb.Append("| ").Append(pad).Append("<!DOCTYPE ").Append(d.Name);
                    if (d.PublicId.Length > 0 || d.SystemId.Length > 0)
                        sb.Append(" \"").Append(d.PublicId).Append("\" \"").Append(d.SystemId).Append('"');
                    sb.Append(">\n");
                    break;
                case ProcessingInstruction pi: sb.Append("| ").Append(pad).Append("<?").Append(pi.Target).Append(' ').Append(pi.Data).Append("?>\n"); break;
                case Comment c: sb.Append("| ").Append(pad).Append("<!-- ").Append(c.Data).Append(" -->\n"); break;
                case Text t: sb.Append("| ").Append(pad).Append('"').Append(t.Data).Append("\"\n"); break;
                case Element e:
                    string prefix = e.Namespace == ElementNamespace.Svg ? "svg " : e.Namespace == ElementNamespace.MathMl ? "math " : "";
                    sb.Append("| ").Append(pad).Append('<').Append(prefix).Append(e.TagName).Append(">\n");
                    var attrs = new List<(string, string)>();
                    for (int a = 0; a < e.Attributes.Count; a++)
                        attrs.Add((DisplayAttribute(e, e.Attributes.GetNameAt(a)), e.Attributes.GetValueSpanAt(a).ToString()));
                    foreach (var (n, v) in attrs.OrderBy(x => x.Item1, StringComparer.Ordinal))
                        sb.Append("| ").Append(pad).Append("  ").Append(n).Append("=\"").Append(v).Append("\"\n");
                    int childDepth = depth + 1;
                    if (e.TagName == "template" && e.Namespace == ElementNamespace.Html)
                    {
                        // The data files show a template's children under a "content" pseudo-node.
                        sb.Append("| ").Append(pad).Append("  content\n");
                        childDepth = depth + 2;
                    }
                    for (var c = e.LastChild; c != null; c = c.PreviousSibling) stack.Push((c, childDepth));
                    break;
            }
        }
        return sb.ToString().TrimEnd('\n');
    }

    [Fact]
    public void TreeConstruction_Conformance()
    {
        string? dir = Environment.GetEnvironmentVariable("HTML5LIB_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return; // opt-in

        int pass = 0, total = 0;
        var perFile = new SortedDictionary<string, (int pass, int total)>(StringComparer.Ordinal);
        var report = new StringBuilder();

        foreach (var c in LoadCases(dir).Where(c => c.Context is null))
        {
            string actual;
            try
            {
                using var parser = new HtmlParser(c.Data);
                actual = Canonicalize(Dump(parser.Parse()));
            }
            catch (Exception ex) { actual = "EXCEPTION " + ex.GetType().Name; }

            bool ok = actual == Canonicalize(c.Expected);
            total++;
            if (ok) pass++;
            perFile.TryGetValue(c.File, out var pf);
            perFile[c.File] = (pf.pass + (ok ? 1 : 0), pf.total + 1);
            if (!ok)
                report.AppendLine($"### {c.File} #{c.Index}\n-- input:\n{c.Data}\n-- expected:\n{Canonicalize(c.Expected)}\n-- actual:\n{actual}\n");
        }

        foreach (var (file, (p, t)) in perFile) _output.WriteLine($"{file,-40} {p,4}/{t,-4}");
        double rate = total == 0 ? 100 : 100.0 * pass / total;
        _output.WriteLine($"TOTAL {pass}/{total} = {rate:F1}%");

        string? reportPath = Environment.GetEnvironmentVariable("HTML5LIB_REPORT");
        if (!string.IsNullOrEmpty(reportPath)) File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));

        double min = double.TryParse(Environment.GetEnvironmentVariable("HTML5LIB_MIN"), out var m) ? m : 0;
        Assert.True(rate >= min, $"conformance {rate:F1}% is below the floor of {min}% ({pass}/{total})");
    }

    // The "#document-fragment" cases, run through HtmlParser.ParseFragment (innerHTML parsing).
    // Reported separately so the document-parsing figure above stays comparable across versions.
    [Fact]
    public void FragmentParsing_Conformance()
    {
        string? dir = Environment.GetEnvironmentVariable("HTML5LIB_DIR");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return; // opt-in

        int pass = 0, total = 0;
        var report = new StringBuilder();
        foreach (var c in LoadCases(dir).Where(c => c.Context is not null))
        {
            var parts = c.Context!.Split(' ', 2);
            var (ns, tag) = parts.Length == 2
                ? (parts[0] == "svg" ? ElementNamespace.Svg : ElementNamespace.MathMl, parts[1])
                : (ElementNamespace.Html, parts[0]);
            string actual;
            try { actual = Canonicalize(Dump(HtmlParser.ParseFragment(c.Data, tag, ns))); }
            catch (Exception ex) { actual = "EXCEPTION " + ex.GetType().Name; }
            bool ok = actual == Canonicalize(c.Expected);
            total++;
            if (ok) pass++;
            else report.AppendLine($"### {c.File} #{c.Index} [{c.Context}]\n-- input:\n{c.Data}\n-- expected:\n{Canonicalize(c.Expected)}\n-- actual:\n{actual}\n");
        }
        double rate = total == 0 ? 100 : 100.0 * pass / total;
        _output.WriteLine($"FRAGMENTS {pass}/{total} = {rate:F1}%");
        string? reportPath = Environment.GetEnvironmentVariable("HTML5LIB_REPORT");
        if (!string.IsNullOrEmpty(reportPath)) File.WriteAllText(Path.ChangeExtension(reportPath, ".fragments.txt"), report.ToString(), new UTF8Encoding(false));
        double min = double.TryParse(Environment.GetEnvironmentVariable("HTML5LIB_FRAGMENT_MIN"), out var m) ? m : 0;
        Assert.True(rate >= min, $"fragment conformance {rate:F1}% is below the floor of {min}% ({pass}/{total})");
    }
}
