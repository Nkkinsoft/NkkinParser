using System.Text.RegularExpressions;

namespace NkkinParser.Extraction;

// Finds a page's main content with the scoring approach popularised by Arc90's Readability and Mozilla's
// Readability.js: paragraphs earn points for their length and commas, pass them to their parent and
// grandparent, class and id names that sound like content or boilerplate add or remove points, link-heavy
// blocks lose points, and the best-scoring container is taken with the siblings that score close to it.
// Every walk is iterative, so very deep input cannot overflow the stack; the source document is never
// changed (each pass works on a copy of <body>).
internal sealed partial class ArticleExtractor
{
    [Flags]
    private enum Pass
    {
        None = 0,
        StripUnlikely = 1,
        WeightClasses = 2,
        CleanConditionally = 4,
        All = StripUnlikely | WeightClasses | CleanConditionally,
    }

    // Words in class and id names. Boilerplate: removed outright in the first pass unless the name also
    // sounds like content. Positive and negative ones weigh a block's score by 25 points either way.
    [GeneratedRegex(@"-ad-|\bads?\b|advert|agegate|banner|breadcrumb|combx|comment|community|consent|cookie|cover-wrap|disqus|extra|footer|gdpr|header|legends|menu|modal|newsletter|related|remark|replies|rss|share|shoutbox|sidebar|skip|skyscraper|social|sponsor|subscribe|supplemental|pager|pagination|popup|promo|toolbar|tweet|widget", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Unlikely();

    [GeneratedRegex(@"and|article|body|column|content|main|post|shadow|story|text", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MaybeContent();

    [GeneratedRegex(@"article|body|content|entry|hentry|h-entry|main|page|post|text|blog|story|prose|markdown|documentation|docs?\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Positive();

    [GeneratedRegex(@"-ad-|\bads?\b|hidden|\bhid\b|banner|combx|comment|com-|contact|footer|gdpr|masthead|media|meta|outbrain|promo|related|scroll|share|shoutbox|sidebar|skyscraper|sponsor|shopping|tags|widget|nav|menu|breadcrumb|toolbar|cookie", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Negative();

    [GeneratedRegex(@"byline|author|dateline|writtenby|p-author", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BylineName();

    private readonly Document _document;
    private readonly ArticleOptions _options;
    private readonly Uri? _baseUri;

    private ArticleExtractor(Document document, ArticleOptions options)
    {
        _document = document;
        _options = options;
        _baseUri = document.GetEffectiveBaseUri();
    }

    public static Article? Extract(Document document, ArticleOptions? options)
    {
        ArgumentNullException.ThrowIfNull(document);
        return new ArticleExtractor(document, options ?? ArticleOptions.Default).Run();
    }

    private Article? Run()
    {
        var body = _document.Body;
        if (body is null) return null;
        var metadata = _document.ExtractMetadata();
        string title = ArticleTitle(metadata.Title);

        Element? best = null;
        int bestLength = -1;
        string? byline = null;
        foreach (var pass in (ReadOnlySpan<Pass>)[Pass.All, Pass.WeightClasses | Pass.CleanConditionally, Pass.CleanConditionally, Pass.None])
        {
            var root = (Element)body.CloneNode(deep: true);
            var (content, foundByline) = Grab(root, pass, title);
            int length = Measure(content).TryGetValue(content, out var stats) ? stats.Text : 0;
            if (length > bestLength)
            {
                best = content;
                bestLength = length;
                byline = foundByline ?? byline;
            }
            if (length >= _options.MinTextLength) break;
        }
        if (best is null || bestLength <= 0) return null;

        Finish(best);
        string? excerpt = metadata.Description;
        if (string.IsNullOrWhiteSpace(excerpt))
        {
            var firstParagraph = best.GetElementsByTagName("p").FirstOrDefault(p => !string.IsNullOrWhiteSpace(p.TextContent));
            excerpt = firstParagraph is null ? null : TextNormalizer.Normalize(firstParagraph.TextContent);
        }

        return new Article(best, title, byline ?? Clean(metadata.Author), excerpt, metadata.SiteName,
            metadata.Language, metadata.Published, Measure(best)[best].Text);
    }

    // -----------------------------------------------------------------------------------------------
    // One pass: prepare the copy, score it, pick the top candidate and its siblings, then clean.

    private (Element Content, string? Byline) Grab(Element root, Pass pass, string title)
    {
        Prepare(root, pass);
        string? byline = null;
        bool titleHeadingRemoved = false;

        // Remove boilerplate and the byline, and collect the blocks that hold paragraphs of text. A removed
        // element is taken out at once and the walk goes on after it, so its subtree is never visited.
        var scoreable = new List<Element>();
        Node? node = root.FirstChild;
        while (node is not null)
        {
            if (node is not Element e)
            {
                node = Following(node, root);
                continue;
            }
            string tag = e.TagName;
            bool remove = false;

            if ((pass & Pass.StripUnlikely) != 0 && IsUnlikely(e))
            {
                remove = true;
            }
            else if (byline is null && IsByline(e) && TextNormalizer.Normalize(e.TextContent) is { Length: > 0 and < 100 } bylineText)
            {
                byline = bylineText;
                remove = true;
            }
            else if (!titleHeadingRemoved && tag is "h1" or "h2" && title.Length > 0 &&
                string.Equals(TextNormalizer.Normalize(e.TextContent), title, StringComparison.OrdinalIgnoreCase))
            {
                titleHeadingRemoved = true;
                remove = true;
            }

            if (remove)
            {
                var next = Following(e, root);
                e.Remove();
                node = next;
                continue;
            }

            if (tag is "p" or "pre" or "td" or "blockquote" || (tag is "div" or "section" or "article" && !HasBlockChild(e)))
                scoreable.Add(e);
            node = e.FirstChild ?? Following(e, root);
        }

        var stats = Measure(root);
        var scores = new Dictionary<Element, double>(ReferenceEqualityComparer.Instance);
        foreach (var block in scoreable)
        {
            var s = stats[block];
            if (s.Text < 25) continue;

            double score = 1 + s.Commas + Math.Min(s.Text / 100, 3);
            int level = 0;
            for (var ancestor = block.Parent as Element; ancestor is not null && level < 5; ancestor = ancestor.Parent as Element, level++)
            {
                if (!scores.ContainsKey(ancestor)) scores[ancestor] = InitialScore(ancestor, pass);
                double divider = level == 0 ? 1 : level == 1 ? 2 : level * 3;
                scores[ancestor] += score / divider;
                if (ReferenceEquals(ancestor, root)) break;
            }
        }

        // Weigh each candidate by how little of its text is link text, and keep the best.
        Element? top = null;
        double topScore = double.MinValue;
        var finals = new Dictionary<Element, double>(ReferenceEqualityComparer.Instance);
        foreach (var (candidate, score) in scores)
        {
            double final = score * (1 - LinkDensity(stats[candidate]));
            finals[candidate] = final;
            if (final > topScore) { topScore = final; top = candidate; }
        }

        if (top is null)
        {
            // Nothing scored: the whole body is the content.
            var all = NewContainer();
            while (root.FirstChild is { } child) all.AppendChild(child);
            Clean(all, pass, finals);
            return (all, byline);
        }

        top = Improve(top, topScore, root, finals);
        topScore = finals.TryGetValue(top, out var improved) ? improved : topScore;

        // Take the top candidate and the siblings that score close to it.
        var content = NewContainer();
        double threshold = Math.Max(10, topScore * 0.2);
        string topClass = top.ClassName;
        var parent = top.Parent;
        if (parent is null || ReferenceEquals(top, root))
        {
            while (top.FirstChild is { } child) content.AppendChild(child);
        }
        else
        {
            var siblings = new List<Element>();
            for (var sibling = parent.FirstChild; sibling is not null; sibling = sibling.NextSibling)
                if (sibling is Element se) siblings.Add(se);

            foreach (var sibling in siblings)
            {
                bool append = ReferenceEquals(sibling, top);
                if (!append)
                {
                    double bonus = topClass.Length > 0 && sibling.ClassName == topClass ? topScore * 0.2 : 0;
                    if (finals.TryGetValue(sibling, out var siblingScore) && siblingScore + bonus >= threshold)
                    {
                        append = true;
                    }
                    else if (sibling.TagName == "p" && stats.TryGetValue(sibling, out var ps))
                    {
                        double density = LinkDensity(ps);
                        string text = sibling.TextContent;
                        if (ps.Text > 80 && density < 0.25) append = true;
                        else if (ps.Text is > 0 and <= 80 && density == 0 && EndsSentence(text)) append = true;
                    }
                }
                if (append) content.AppendChild(sibling);
            }
        }

        Clean(content, pass, finals);
        return (content, byline);
    }

    // Moves up from the top candidate when the page spreads its content across siblings: to the ancestor
    // that holds at least three of the other strong candidates, past wrappers with a single child, and
    // to a parent that scores higher.
    private static Element Improve(Element top, double topScore, Element root, Dictionary<Element, double> finals)
    {
        var alternatives = finals
            .Where(kv => !ReferenceEquals(kv.Key, top) && kv.Value >= topScore * 0.75)
            .OrderByDescending(kv => kv.Value)
            .Take(5)
            .Select(kv => kv.Key)
            .ToList();
        if (alternatives.Count >= 3)
        {
            int levels = 0;
            for (var ancestor = top.Parent as Element; ancestor is not null && levels < 10; ancestor = ancestor.Parent as Element, levels++)
            {
                int contained = 0;
                foreach (var alt in alternatives)
                    if (ancestor.Contains(alt)) contained++;
                if (contained >= 3)
                {
                    top = ancestor;
                    break;
                }
                if (ReferenceEquals(ancestor, root)) break;
            }
        }

        double last = finals.TryGetValue(top, out var s) ? s : topScore;
        double floor = last / 3;
        for (var parent = top.Parent as Element; parent is not null && !ReferenceEquals(top, root); parent = parent.Parent as Element)
        {
            if (!finals.TryGetValue(parent, out var parentScore))
            {
                if (ReferenceEquals(parent, root)) break;
                continue;
            }
            if (parentScore < floor) break;
            if (parentScore > last)
            {
                top = parent;
                break;
            }
            last = parentScore;
            if (ReferenceEquals(parent, root)) break;
        }

        while (!ReferenceEquals(top, root) && top.Parent is Element only && !ReferenceEquals(only, root) && only.ChildElementCount == 1)
            top = only;
        return top;
    }

    // -----------------------------------------------------------------------------------------------
    // Preparation and cleaning

    private static void Prepare(Element root, Pass pass)
    {
        var remove = new List<Node>();
        Node? node = root.FirstChild;
        while (node is not null)
        {
            bool drop = node switch
            {
                Comment or ProcessingInstruction => true,
                Element e => IsAlwaysRemoved(e, pass),
                _ => false,
            };
            if (drop)
            {
                remove.Add(node);
            }
            else if (node.FirstChild is { } child)
            {
                node = child;
                continue;
            }
            while (node.NextSibling is null)
            {
                node = node.Parent;
                if (node is null || ReferenceEquals(node, root)) { node = null; break; }
            }
            node = node?.NextSibling;
        }
        foreach (var n in remove) n.Remove();
    }

    private static bool IsAlwaysRemoved(Element e, Pass pass)
    {
        // An SVG outside a figure is usually an icon; MathML is content.
        if (e.Namespace != ElementNamespace.Html) return e.TagName == "svg" && e.Parent is not Element { TagName: "figure" };
        switch (e.TagName)
        {
            case "script" or "style" or "noscript" or "template" or "link" or "meta" or "base" or "object" or "embed"
                or "iframe" or "frame" or "frameset" or "canvas" or "dialog" or "button" or "input" or "select"
                or "textarea" or "label" or "option" or "datalist":
                return true;
            case "nav" or "aside" or "footer" or "form" when (pass & Pass.StripUnlikely) != 0:
                return true;
        }
        var attributes = e.ReadAttributes;
        if (attributes.Contains("hidden")) return true;
        if (attributes.TryGetSpan("aria-hidden", out var ariaHidden) && ariaHidden.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (attributes.TryGetSpan("style", out var style) && HasHiddenStyle(style))
            return true;
        return false;
    }

    private static bool HasHiddenStyle(ReadOnlySpan<char> style)
    {
        int i = 0;
        while (i < style.Length)
        {
            int semi = style.Slice(i).IndexOf(';');
            var decl = semi < 0 ? style.Slice(i) : style.Slice(i, semi);
            int colon = decl.IndexOf(':');
            if (colon > 0)
            {
                var prop = decl.Slice(0, colon).Trim();
                var val = StripCssImportant(decl.Slice(colon + 1));
                if ((prop.Equals("display", StringComparison.OrdinalIgnoreCase) && val.Equals("none", StringComparison.OrdinalIgnoreCase)) ||
                    (prop.Equals("visibility", StringComparison.OrdinalIgnoreCase) && val.Equals("hidden", StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            if (semi < 0) break;
            i += semi + 1;
        }
        return false;
    }

    private static ReadOnlySpan<char> StripCssImportant(ReadOnlySpan<char> value)
    {
        value = value.Trim();
        int bang = value.IndexOf('!');
        if (bang >= 0 && value.Slice(bang + 1).Trim().Equals("important", StringComparison.OrdinalIgnoreCase))
            value = value.Slice(0, bang).Trim();
        return value;
    }

    private static bool IsUnlikely(Element e)
    {
        if (e.TagName is "body" or "a" or "article" or "main" or "table" or "tbody" or "tr" or "td" or "th" or "pre" or "code") return false;
        if (e.ReadAttributes.TryGetSpan("role", out var role) &&
            role is "menu" or "menubar" or "complementary" or "navigation" or "alert" or "alertdialog" or "dialog" or "banner" or "contentinfo")
            return true;

        string names = ClassAndId(e);
        if (names.Length == 0 || !Unlikely().IsMatch(names) || MaybeContent().IsMatch(names)) return false;
        for (var ancestor = e.Parent as Element; ancestor is not null; ancestor = ancestor.Parent as Element)
            if (ancestor.TagName is "table" or "pre" or "code") return false;
        return true;
    }

    private static bool IsByline(Element e)
    {
        var attributes = e.ReadAttributes;
        if (attributes.TryGetSpan("rel", out var rel) && rel.Equals("author", StringComparison.OrdinalIgnoreCase)) return true;
        if (attributes.TryGetSpan("itemprop", out var itemprop) && itemprop.Contains("author", StringComparison.OrdinalIgnoreCase)) return true;
        string names = ClassAndId(e);
        return names.Length > 0 && BylineName().IsMatch(names);
    }

    // Removes blocks that look like boilerplate inside the chosen content: forms, link lists, image
    // galleries without text, and blocks with negative weight. Inner blocks are judged first.
    private static void Clean(Element content, Pass pass, Dictionary<Element, double> scores)
    {
        bool weigh = (pass & Pass.WeightClasses) != 0;

        foreach (var heading in content.GetElementsByTagName("h1"))
            heading.TagName = "h2";
        foreach (var e in content.Descendants().ToList())
        {
            if (e.TagName is "form" or "fieldset" or "footer" or "aside" or "nav" && (pass & Pass.CleanConditionally) != 0) { e.Remove(); continue; }
            if (weigh && e.TagName is "h2" or "h3" && ClassWeight(e) < 0) e.Remove();
        }

        if ((pass & Pass.CleanConditionally) != 0)
        {
            var stats = Measure(content);
            var blocks = CollectBlocks(content);
            // What has been removed inside each block so far. In reverse document order inner blocks
            // come first, so a block's own figure is final when it is judged, and handing it to the
            // nearest enclosing block keeps every step O(1): walking all the ancestors to subtract a
            // removed block was O(depth) per block, quadratic on deeply nested pages.
            var removedBelow = new Stats[blocks.Count];
            for (int i = blocks.Count - 1; i >= 0; i--)
            {
                var (block, enclosing, inFigure) = blocks[i];
                var measured = stats.TryGetValue(block, out var found) ? found : default;
                var current = measured;
                current.Subtract(removedBelow[i]);
                bool remove = ShouldRemove(block, current, inFigure, weigh, scores);
                if (remove) block.Remove();
                if (enclosing >= 0) removedBelow[enclosing].Add(remove ? measured : removedBelow[i]);
            }
        }

        // Headings left with nothing after them (their link list was removed), from the end backwards.
        while (LastElementDeep(content) is { TagName: "h2" or "h3" or "h4" or "h5" or "h6" } trailing && trailing.NextSibling is null)
            trailing.Remove();

        // Paragraphs left empty.
        foreach (var p in content.GetElementsByTagName("p"))
        {
            if (p.TextContent.AsSpan().Trim().IsEmpty && p.GetElementsByTagName("img").Length == 0) p.Remove();
        }
    }

    private static bool ShouldRemove(Element block, in Stats st, bool inFigure, bool weigh, Dictionary<Element, double> scores)
    {
        if (block.TagName == "table" && IsDataTable(block)) return false;
        if (st.Code > 0 || block.TagName == "figure" && st.Images > 0) return false;

        double weight = weigh ? ClassWeight(block) : 0;
        double score = scores.TryGetValue(block, out var s) ? s : 0;
        if (weight + score < 0) return true;
        if (st.Commas >= 10) return false;

        int paragraphs = st.Paragraphs - (block.TagName == "p" ? 1 : 0);
        int items = st.Items - 100;
        bool isList = block.TagName is "ul" or "ol";
        double density = LinkDensity(st);

        if (st.Images > 1 && paragraphs / (double)st.Images < 0.5 && !inFigure) return true;
        if (!isList && items > paragraphs) return true;
        if (st.Inputs > paragraphs / 3) return true;
        if (!isList && st.Text < 25 && (st.Images == 0 || st.Images > 2)) return true;
        if (!isList && weight < 25 && density > 0.2) return true;
        if (weight >= 25 && density > 0.5) return true;
        if (isList && density > 0.5 && st.Text < 1000) return true;
        return false;
    }

    private static bool IsDataTable(Element table)
    {
        if (table.ReadAttributes.TryGetSpan("role", out var role) && role.SequenceEqual("presentation")) return false;
        if (table.ReadAttributes.Contains("summary") || table.GetElementsByTagName("caption").Length > 0 || table.GetElementsByTagName("th").Length > 0) return true;
        var rows = table.GetElementsByTagName("tr");
        int columns = rows.Length == 0 ? 0 : rows.Max(r => r.ChildElementCount);
        return rows.Length >= 10 || columns > 4;
    }

    // Strips presentational attributes and makes URLs absolute.
    private void Finish(Element content)
    {
        foreach (var e in content.Descendants())
        {
            var attributes = e.ReadAttributes;
            if (attributes.Count == 0) continue;
            var names = new List<string>();
            for (int i = 0; i < attributes.Count; i++) names.Add(attributes.GetNameAt(i));
            foreach (var name in names)
            {
                bool keep = name is "href" or "src" or "srcset" or "alt" or "title" or "colspan" or "rowspan" or "headers"
                    or "scope" or "lang" or "dir" or "datetime" or "cite" or "start" or "type" or "value" or "width" or "height"
                    || (_options.KeepClasses && name is "class" or "id")
                    || (name == "class" && e.TagName == "code") // keeps language-xxx on code blocks
                    || e.Namespace != ElementNamespace.Html;
                if (!keep) e.RemoveAttribute(name);
            }

            if (!_options.ResolveUrls) continue;
            foreach (var name in (ReadOnlySpan<string>)["href", "src"])
            {
                var value = e.GetAttribute(name);
                if (value is null || value.StartsWith('#') || value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) continue;
                if (Document.ResolveUrlWithBase(value, _baseUri) is { } absolute) e.SetAttribute(name, absolute.AbsoluteUri);
            }
            if (e.GetAttribute("srcset") is { Length: > 0 } srcset) e.SetAttribute("srcset", ResolveSrcset(srcset));
        }
    }

    private string ResolveSrcset(string srcset)
    {
        var parsed = SrcsetParser.Parse(srcset);
        var parts = new List<string>(parsed.Count);
        foreach (var (url, descriptor) in parsed)
        {
            string resolvedUrl = Document.ResolveUrlWithBase(url, _baseUri)?.AbsoluteUri ?? url;
            parts.Add(descriptor.Length == 0 ? resolvedUrl : resolvedUrl + " " + descriptor);
        }
        return string.Join(", ", parts);
    }

    // -----------------------------------------------------------------------------------------------
    // Measures

    private struct Stats
    {
        public int Text;
        public int Link;
        public int Commas;
        public int Paragraphs;
        public int Images;
        public int Items;
        public int Inputs;
        public int Code;

        public void Subtract(in Stats other)
        {
            Text -= other.Text;
            Link -= other.Link;
            Commas -= other.Commas;
            Paragraphs -= other.Paragraphs;
            Images -= other.Images;
            Items -= other.Items;
            Inputs -= other.Inputs;
            Code -= other.Code;
        }

        public void Add(in Stats other)
        {
            Text += other.Text;
            Link += other.Link;
            Commas += other.Commas;
            Paragraphs += other.Paragraphs;
            Images += other.Images;
            Items += other.Items;
            Inputs += other.Inputs;
            Code += other.Code;
        }
    }

    // Text length, link text length and commas of every element under (and including) `root`, in one
    // pass: elements in document order, then each element's totals added to its parent in reverse.
    private static bool IsCleanableBlock(string tag) => tag is "table" or "ul" or "ol" or "div" or "section" or "header" or "figure";

    // The blocks that conditional cleaning judges, in document order, each with the index of the
    // nearest enclosing block (-1 for none) and whether it is, or sits inside, a figure. One
    // iterative walk; template content is inert.
    private static List<(Element Block, int Enclosing, bool InFigure)> CollectBlocks(Element root)
    {
        var blocks = new List<(Element, int, bool)>();
        var levels = new Stack<(int Block, bool InFigure)>();
        int enclosing = -1;
        bool inFigure = root.Closest("figure") is not null;
        Node? node = root.FirstChild;
        while (node is not null)
        {
            if (node is Element e)
            {
                bool selfInFigure = inFigure || e.TagName == "figure";
                int self = enclosing;
                if (IsCleanableBlock(e.TagName))
                {
                    blocks.Add((e, enclosing, selfInFigure));
                    self = blocks.Count - 1;
                }
                if (!e.IsTemplate && e.FirstChild is { } child)
                {
                    levels.Push((enclosing, inFigure));
                    (enclosing, inFigure) = (self, selfInFigure);
                    node = child;
                    continue;
                }
            }
            while (node.NextSibling is null)
            {
                node = node.Parent;
                if (node is null || ReferenceEquals(node, root)) { node = null; break; }
                (enclosing, inFigure) = levels.Pop();
            }
            node = node?.NextSibling;
        }
        return blocks;
    }

    private static Dictionary<Element, Stats> Measure(Element root)
    {
        var stats = new Dictionary<Element, Stats>(ReferenceEqualityComparer.Instance);
        var order = new List<Element> { root };
        stats[root] = default;
        Node? node = root.FirstChild;
        while (node is not null)
        {
            if (node is Text text && node.Parent is Element owner && stats.TryGetValue(owner, out var own))
            {
                own.Text += CountText(text.Data, out int commas);
                own.Commas += commas;
                stats[owner] = own;
            }
            else if (node is Element e)
            {
                order.Add(e);
                stats[e] = default;
                if (!e.IsTemplate && e.FirstChild is { } child)
                {
                    node = child;
                    continue;
                }
            }
            while (node.NextSibling is null)
            {
                node = node.Parent;
                if (node is null || ReferenceEquals(node, root)) { node = null; break; }
            }
            node = node?.NextSibling;
        }

        for (int i = order.Count - 1; i >= 0; i--)
        {
            var e = order[i];
            var s = stats[e];
            switch (e.TagName)
            {
                case "a": s.Link = s.Text; break;
                case "p": s.Paragraphs++; break;
                case "img": s.Images++; break;
                case "li": s.Items++; break;
                case "input": s.Inputs++; break;
                case "pre": s.Code++; break;
            }
            stats[e] = s;
            if (i > 0 && e.Parent is Element parent && stats.TryGetValue(parent, out var ps))
            {
                ps.Add(s);
                stats[parent] = ps;
            }
        }
        return stats;
    }

    // Characters other than HTML whitespace, and commas in the scripts that use other comma forms.
    private static int CountText(string data, out int commas)
    {
        int length = 0;
        commas = 0;
        foreach (char c in data)
        {
            if (c is ' ' or '\t' or '\n' or '\r' or '\f') continue;
            length++;
            if (c is ',' or '\u060C' or '\uFE50' or '\uFE10' or '\uFE11' or '\u2E41' or '\u2E34' or '\u2E32' or '\uFF0C' or '\u3001') commas++;
        }
        return length;
    }

    private static double LinkDensity(Stats s) => s.Text == 0 ? 0 : (double)s.Link / s.Text;

    private static double InitialScore(Element e, Pass pass)
    {
        double score = e.TagName switch
        {
            "div" or "article" or "main" or "section" => 5,
            "pre" or "td" or "blockquote" => 3,
            "address" or "ol" or "ul" or "dl" or "dd" or "dt" or "li" or "form" => -3,
            "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "th" => -5,
            _ => 0,
        };
        if (e.TagName is "article" or "main") score += 10;
        if ((pass & Pass.WeightClasses) != 0) score += ClassWeight(e);
        return score;
    }

    private static double ClassWeight(Element e)
    {
        double weight = 0;
        var attributes = e.ReadAttributes;
        if (attributes.TryGetSpan("class", out var cls) && !cls.IsEmpty)
        {
            if (Negative().IsMatch(cls)) weight -= 25;
            if (Positive().IsMatch(cls)) weight += 25;
        }
        if (attributes.TryGetSpan("id", out var id) && !id.IsEmpty)
        {
            if (Negative().IsMatch(id)) weight -= 25;
            if (Positive().IsMatch(id)) weight += 25;
        }
        return weight;
    }

    // -----------------------------------------------------------------------------------------------
    // Small helpers

    private static Element NewContainer() => new() { TagName = "div" };

    private static string ClassAndId(Element e)
    {
        var attributes = e.ReadAttributes;
        attributes.TryGetSpan("class", out var cls);
        attributes.TryGetSpan("id", out var id);
        if (cls.IsEmpty) return id.ToString();
        if (id.IsEmpty) return cls.ToString();
        return string.Concat(cls, " ", id);
    }

    private static bool HasBlockChild(Element e)
    {
        for (var child = e.FirstChild; child is not null; child = child.NextSibling)
            if (child is Element { TagName: "blockquote" or "dl" or "div" or "img" or "ol" or "p" or "pre" or "table" or "ul"
                    or "section" or "article" or "header" or "footer" or "nav" or "aside" or "figure" or "main" or "form"
                    or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "hr" or "video" or "audio" })
                return true;
        return false;
    }

    // The last element child, following last children down while an element is its parent's last
    // node: the element that ends the content.
    private static Element? LastElementDeep(Element content)
    {
        Element? last = null;
        for (var node = content.LastChild; node is not null; node = node.LastChild)
        {
            while (node is Text t && t.Data.AsSpan().Trim().IsEmpty && node.PreviousSibling is { } previous) node = previous;
            if (node is not Element e) break;
            last = e;
            if (e.TagName is "h2" or "h3" or "h4" or "h5" or "h6") break;
        }
        return last;
    }

    // The node after `node` and its subtree, in document order, inside `root`; null at the end.
    private static Node? Following(Node node, Node root)
    {
        while (node.NextSibling is null)
        {
            var parent = node.Parent;
            if (parent is null || ReferenceEquals(parent, root)) return null;
            node = parent;
        }
        return node.NextSibling;
    }

    private static bool EndsSentence(string text)
    {
        var trimmed = text.AsSpan().TrimEnd();
        return trimmed.Length > 0 && trimmed[^1] is '.' or '!' or '?' or '。' or '！' or '？';
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : TextNormalizer.Normalize(value);

    // The page title without the site name: "Post title | Site" -> "Post title". A part is dropped only
    // when what is left still has three words or more.
    private string ArticleTitle(string pageTitle)
    {
        string title = TextNormalizer.Normalize(pageTitle);
        string original = title;
        foreach (var separator in (ReadOnlySpan<string>)[" | ", " - ", " – ", " — ", " » ", " :: ", " / ", " · "])
        {
            int last = title.LastIndexOf(separator, StringComparison.Ordinal);
            if (last <= 0) continue;
            string head = title[..last];
            if (WordCount(head) >= 3)
            {
                title = head;
            }
            else
            {
                int first = title.IndexOf(separator, StringComparison.Ordinal);
                string tail = title[(first + separator.Length)..];
                if (WordCount(tail) >= 3 && WordCount(head) < 3) title = WordCount(head) >= 2 ? head : tail;
            }
            break;
        }

        // No title, a short or long one, or a page with one main heading that the title starts with: use the heading.
        var headings = _document.Body?.GetElementsByTagName("h1") ?? [];
        if (title.Length == 0 && headings.Length > 0) return TextNormalizer.Normalize(headings[0].TextContent);
        if (headings.Length == 1)
        {
            string heading = TextNormalizer.Normalize(headings[0].TextContent);
            if (heading.Length > 0 && (title.Length is < 15 or > 150 || original.StartsWith(heading, StringComparison.OrdinalIgnoreCase) && WordCount(heading) >= WordCount(title)))
                title = heading;
        }
        return title;
    }

    private static int WordCount(string s)
    {
        int count = 0;
        bool inWord = false;
        foreach (char c in s)
        {
            bool space = char.IsWhiteSpace(c);
            if (!space && !inWord) count++;
            inWord = !space;
        }
        return count;
    }
}
