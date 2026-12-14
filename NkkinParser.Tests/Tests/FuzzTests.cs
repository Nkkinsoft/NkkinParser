using System.Text;
using Xunit;

namespace NkkinParser.Tests;

/// <summary>
/// Seeded, deterministic fuzzing: random markup built from a hostile vocabulary must never hang,
/// throw or corrupt the tree, and serializing then re-parsing must reach a fixed point.
/// </summary>
public class FuzzTests
{
    private static readonly string[] Vocabulary =
    {
        "<div>", "</div>", "<p>", "</p>", "<b>", "</b>", "<i>", "</i>", "<a href=x>", "</a>", "<em>", "</em>",
        "<ul>", "</ul>", "<ol>", "</ol>", "<li>", "</li>", "<dl>", "<dt>", "<dd>", "<h1>", "</h1>", "<h2>",
        "<table>", "</table>", "<tr>", "</tr>", "<td>", "</td>", "<th>", "<tbody>", "<caption>", "<span>", "</span>",
        "<pre>", "</pre>", "<textarea>", "</textarea>", "<script>", "</script>", "<style>", "</style>", "<title>", "</title>",
        "<br>", "<br/>", "<img src=a>", "<input value='v'>", "<hr>", "<html>", "</html>", "<head>", "</head>", "<body>", "</body>",
        "<!--c-->", "<!-->", "<!--", "-->", "<!DOCTYPE html>", "<![CDATA[x]]>", "<?php x ?>", "<!x>",
        "<", ">", "</", "<>", "</>", "&", "&amp;", "&lt;", "&#65;", "&#x41;", "&#0;", "&#xFFFFFFFF;", "&bogus;", "&copy",
        "text", " ", "\n", "\t", "  x  ", "é", " ", "\0",
        "<div class='a b' id=z>", "<a href=\"", "'", "\"", "=", "/", "<x-custom>", "</x-custom>", "<svg>", "<math>",
        "<DIV>", "</DIV>", "<B>", "<option>", "<select>", "<form>", "<button>", "<nobr>", "<font>", "<u>", "<s>",
    };

    private static readonly string NL = Environment.NewLine;

    // FUZZ_SEED / FUZZ_ITER override the defaults to hunt for new failures locally.
    private static int Env(string name, int fallback) =>
        int.TryParse(Environment.GetEnvironmentVariable(name), out var v) ? v : fallback;

    private static string Generate(Random rng)
    {
        int count = rng.Next(1, 70);
        var sb = new StringBuilder();
        for (int i = 0; i < count; i++) sb.Append(Vocabulary[rng.Next(Vocabulary.Length)]);
        return sb.ToString();
    }

    // Iterative: verifies every parent/sibling link is mutually consistent.
    private static int CheckIntegrity(Node root)
    {
        int count = 0;
        var stack = new Stack<Node>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            count++;
            Node? prev = null;
            for (var c = node.FirstChild; c != null; c = c.NextSibling)
            {
                Assert.Same(node, c.Parent);
                Assert.Same(prev, c.PreviousSibling);
                prev = c;
                stack.Push(c);
                Assert.True(count < 5_000_000, "tree has a cycle");
            }
            Assert.Same(prev, node.LastChild);
        }
        return count;
    }

    private static T WithTimeout<T>(Func<T> work, int seconds = 120)
    {
        var task = Task.Factory.StartNew(work, TaskCreationOptions.LongRunning);
        Assert.True(task.Wait(TimeSpan.FromSeconds(seconds)), "fuzz run did not finish (possible infinite loop)");
        return task.Result;
    }

    [Fact]
    public void RandomMarkup_NeverHangsThrowsOrCorruptsTheTree()
    {
        WithTimeout(() =>
        {
            var rng = new Random(Env("FUZZ_SEED", 20260921));
            for (int i = 0; i < Env("FUZZ_ITER", 4000); i++)
            {
                string input = Generate(rng);
                try
                {
                    using var parser = new HtmlParser(input);
                    var doc = parser.Parse();
                    CheckIntegrity(doc);
                    HtmlSerializer.Serialize(doc);
                    _ = doc.DocumentElement?.TextContent;
                }
                catch (Exception ex) when (ex is not Xunit.Sdk.XunitException)
                {
                    throw new Exception($"iteration {i} threw on input: {input}", ex);
                }
            }
            return 0;
        });
    }

    [Fact]
    public void SerializeThenReparse_ReachesAFixedPoint()
    {
        WithTimeout(() =>
        {
            var rng = new Random(Env("FUZZ_SEED", 7));
            var unstable = new List<string>();
            for (int i = 0; i < Env("FUZZ_ITER", 2000); i++)
            {
                string input = Generate(rng);
                using var p1 = new HtmlParser(input);
                string once = HtmlSerializer.Serialize(p1.Parse());
                using var p2 = new HtmlParser(once);
                string twice = HtmlSerializer.Serialize(p2.Parse());
                using var p3 = new HtmlParser(twice);
                string thrice = HtmlSerializer.Serialize(p3.Parse());
                if (twice != thrice) unstable.Add(input + NL + "  ONCE:   " + once + NL + "  TWICE:  " + twice + NL + "  THRICE: " + thrice);
            }
            Assert.True(unstable.Count == 0, $"{unstable.Count} inputs never stabilised; first: {string.Join(NL + "----" + NL, unstable.Take(6))}");
            return 0;
        });
    }

    [Fact]
    public void RandomSelectors_NeverHangOrCrash()
    {
        string[] pieces = { "div", "p", ".a", "#z", "[href]", "[a=b]", "[a^='x' i]", ":first-child", ":nth-child(2n+1)", ":not(p)", ":not(a, b)",
            " ", ">", "+", "~", ",", "*", "(", ")", "[", "]", "'", "\"", ":", ":unknown", ":nth-of-type(", "\\", "::before", "ü" };
        using var parser = new HtmlParser("<div class='a' id=z><p>x</p><a href=q>y</a></div><ul><li>1<li>2</ul>");
        var doc = parser.Parse();
        WithTimeout(() =>
        {
            var rng = new Random(Env("FUZZ_SEED", 99));
            for (int i = 0; i < Env("FUZZ_ITER", 5000); i++)
            {
                var sb = new StringBuilder();
                int n = rng.Next(1, 8);
                for (int k = 0; k < n; k++) sb.Append(pieces[rng.Next(pieces.Length)]);
                try { _ = doc.QuerySelectorAll(sb.ToString()).ToList(); }
                catch (ArgumentException) { /* rejecting malformed selectors is fine */ }
                catch (FormatException) { }
                catch (Exception ex) { throw new Exception($"selector threw: {sb}", ex); }
            }
            return 0;
        });
    }
}
