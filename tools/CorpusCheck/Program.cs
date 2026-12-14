// Compares NkkinParser with AngleSharp on a folder of saved HTML pages:
//   * the DOM is well formed (parent/sibling links agree),
//   * body text matches once whitespace is ignored,
//   * a set of CSS selectors returns the same number of elements (indexed and not),
//   * serialize -> reparse -> serialize reaches a fixed point.
// Usage: dotnet run -c Release --project tools/CorpusCheck -- <folder-with-html-files>
// Fetch pages with tools/fetch-corpus.sh. A non-zero exit code means a difference was found.
using System.Diagnostics;
using System.Text;
using NkkinParser;

string dir = args[0];
string[] selectors =
{
    "*", "a[href]", "div", "p", "img", "span", "li", "ul > li", "h1, h2, h3", "[class]", "a[href^='http']", "table tr", "td",
    "input", "script", "link[rel=stylesheet]", "div > p", "p:first-child", "li:nth-child(2n+1)", "[id]", "a:not([href])",
    "p + p", "h2 ~ p", "a[href$='.pdf' i]", "div p a", "body > div", "section article", "svg path", "select option", "form input[type=text]",
};

string Strip(string s) { var sb = new StringBuilder(s.Length); foreach (var c in s) if (!char.IsWhiteSpace(c)) sb.Append(c); return sb.ToString(); }

int totalFiles = 0, textDiffs = 0, selDiffs = 0, selChecks = 0, unstable = 0, integrity = 0;
double nkkinMs = 0, angleMs = 0;
foreach (var file in Directory.GetFiles(dir, "*.html").OrderBy(f => f, StringComparer.Ordinal))
{
    totalFiles++;
    var bytes = File.ReadAllBytes(file);
    string name = Path.GetFileName(file);

    var sw = Stopwatch.StartNew();
    using var np = new HtmlParser(bytes);
    var ndoc = np.Parse();
    nkkinMs += sw.Elapsed.TotalMilliseconds;

    sw.Restart();
    var ap = new AngleSharp.Html.Parser.HtmlParser();
    var adoc = ap.ParseDocument(new MemoryStream(bytes));
    angleMs += sw.Elapsed.TotalMilliseconds;

    // tree integrity
    var stack = new Stack<Node>(); stack.Push(ndoc); int nodes = 0; bool ok = true;
    while (stack.Count > 0)
    {
        var n = stack.Pop(); nodes++; Node? prev = null;
        for (var c = n.FirstChild; c != null; c = c.NextSibling)
        {
            if (!ReferenceEquals(c.Parent, n) || !ReferenceEquals(c.PreviousSibling, prev)) ok = false;
            prev = c; stack.Push(c);
        }
        if (!ReferenceEquals(prev, n.LastChild)) ok = false;
    }
    if (!ok) { integrity++; Console.WriteLine($"[{name}] TREE INTEGRITY FAILURE"); }

    // text comparison (whitespace stripped)
    var ntext = Strip(ndoc.QuerySelector("body")?.TextContent ?? "");
    var atext = Strip(adoc.Body?.TextContent ?? "");
    if (ntext != atext)
    {
        textDiffs++;
        int i = 0; while (i < Math.Min(ntext.Length, atext.Length) && ntext[i] == atext[i]) i++;
        Console.WriteLine($"[{name}] TEXT differs: nkkin={ntext.Length} angle={atext.Length} first diff @ {i}: nkkin='{ntext.Substring(i, Math.Min(50, ntext.Length - i))}' angle='{atext.Substring(i, Math.Min(50, atext.Length - i))}'");
    }

    // selector counts
    var index = new NkkinParser.Indexing.DocumentIndex(ndoc);
    foreach (var sel in selectors)
    {
        selChecks++;
        int nc, ac;
        try { nc = ndoc.QuerySelectorAll(sel, index).Length; } catch (Exception ex) { nc = -1; Console.WriteLine($"[{name}] '{sel}' threw {ex.GetType().Name}"); }
        try { ac = adoc.QuerySelectorAll(sel).Length; } catch { ac = -2; }
        int nc2 = ndoc.QuerySelectorAll(sel).Length;   // unindexed must agree with indexed
        if (nc != nc2) Console.WriteLine($"[{name}] '{sel}' indexed={nc} unindexed={nc2}");
        if (nc != ac) { selDiffs++; Console.WriteLine($"[{name}] '{sel}': nkkin={nc} angle={ac}"); }
    }

    // serialize -> reparse fixed point
    string once = HtmlSerializer.Serialize(ndoc);
    using var p2 = new HtmlParser(once); string twice = HtmlSerializer.Serialize(p2.Parse());
    using var p3 = new HtmlParser(twice); string thrice = HtmlSerializer.Serialize(p3.Parse());
    if (twice != thrice) { unstable++; Console.WriteLine($"[{name}] serialize/reparse NOT stable ({twice.Length} vs {thrice.Length})"); }
    Console.WriteLine($"{name,-10} {bytes.Length,8} bytes  {nodes,7} nodes");
}
Console.WriteLine($"\nfiles={totalFiles} textDiffs={textDiffs} selectorDiffs={selDiffs}/{selChecks} unstable={unstable} integrity={integrity}");
Console.WriteLine($"parse time total: nkkin={nkkinMs:F0} ms  angle={angleMs:F0} ms (single cold pass)");
return textDiffs + selDiffs + unstable + integrity == 0 ? 0 : 1;
