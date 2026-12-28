<p align="center">
  <img src="assets/nkkinparser-banner.png" alt="NkkinParser: fast HTML5 parsing and CSS selectors for .NET" width="100%">
</p>

# NkkinParser

**A fast, low-allocation HTML5 parser and CSS selector engine for .NET 10 and .NET 11.**

[![NuGet](https://img.shields.io/nuget/v/NkkinParser.svg)](https://www.nuget.org/packages/NkkinParser)
[![NuGet downloads](https://img.shields.io/nuget/dt/NkkinParser.svg)](https://www.nuget.org/packages/NkkinParser)
[![.NET 10 | 11](https://img.shields.io/badge/.NET-10%20%7C%2011-blue.svg)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![Stars](https://img.shields.io/github/stars/Nkkinsoft/NkkinParser?style=social)](https://github.com/Nkkinsoft/NkkinParser/stargazers)

NkkinParser turns real-world, messy HTML into a DOM the way a browser would, then lets you query it with CSS selectors. It has **no dependencies**, and on the benchmarks in this repo it parses roughly **2.7× faster than AngleSharp and 3.3× faster than HtmlAgilityPack** with about half of AngleSharp's allocations. Its indexed selector queries run about 1.8× faster than AngleSharp's at 0.4× the allocation ([details and caveats](#performance)).

It is checked three ways: **all 1,740 html5lib tree-construction cases and all 206 fragment cases**, **28 real web pages that match AngleSharp** on body text and 840 selector results, and **seeded fuzzing** for hangs, crashes and corrupt trees ([how](#how-it-is-verified)).

- [Install](#install) · [Migrating from HtmlAgilityPack or AngleSharp](#migrating-from-htmlagilitypack-or-anglesharp) · [Quick start](#quick-start) · [Usage](#usage) · [Editing the DOM](#navigating-and-editing-the-dom) · [CSS selectors](#supported-css-selectors)
- [How the DOM behaves](#how-the-dom-behaves) · [Performance](#performance) · [Verification](#how-it-is-verified)
- [Limitations](#limitations) · [Development](#development)

## Install

NkkinParser targets `net10.0` and `net11.0`, has no external dependencies, and is trim- and Native-AOT-compatible. Query results are `ImmutableArray<Element>`: use `.Length` (not `.Count`).

```bash
dotnet add package NkkinParser
```

The package is on [nuget.org](https://www.nuget.org/packages/NkkinParser).

### Migrating from HtmlAgilityPack or AngleSharp

Two guides map each API call to its NkkinParser equivalent, with code samples and the behaviour differences to check:

- [From HtmlAgilityPack](docs/migrating-from-htmlagilitypack.md), including an XPath-to-CSS table
- [From AngleSharp](docs/migrating-from-anglesharp.md)

## Quick start

```csharp
using NkkinParser;

var document = HtmlParser.Parse(html);

foreach (var link in document.QuerySelectorAll("a[href]"))
    Console.WriteLine($"{link.TextContent} -> {link.GetAttribute("href")}");

Console.WriteLine(document.Title);
Console.WriteLine(document.ToPlainText());   // readable text, one block per line
```

`GetAttribute(name)` returns `null` when the attribute is missing; `Attributes.Get(name)` returns an empty string instead. For parse loops, or to read `DetectedEncoding`, keep the parser: `using var parser = new HtmlParser(html); var document = parser.Parse();`.

## What you get

| | |
|---|---|
| **Browser-like DOM** | Implied `<html>`/`<head>`/`<body>`, the WHATWG *adoption agency algorithm* for misnested formatting (`<b><i></b></i>`), tables with foster-parenting and implied `tbody`/`tr`, `<template>`, auto-closing `<p>`/`<li>`/`<dt>`/`<dd>`/headings/`<option>`/ruby, scope-aware end tags, and correct raw-text handling for `<script>`, `<style>`, `<title>`, `<textarea>`, `<iframe>`, `<xmp>`. |
| **Inline SVG & MathML** | Elements carry `Element.Namespace`, keep their camelCase names (`viewBox`, `foreignObject`), honour `/>`, and hand HTML back at integration points. |
| **Character references** | All 2,231 WHATWG named entities, legacy names without a semicolon (`&copy 2020`), the attribute ambiguity rule (`?a=1&copy=2` is left alone), and numeric references including emoji and invalid code points. |
| **Encodings** | BOM, HTTP `Content-Type` charset and `<meta charset>`, in the browser's order of priority; `latin1`/`iso-8859-1`/`ascii` mean windows-1252, as in browsers. |
| **CSS selectors** | Selectors Level 4 essentials, including `:is()`, `:where()`, `:has()` and `:nth-child(An+B of S)`, form-state pseudo-classes and CSS escapes. Compiled once and cached process-wide, optionally accelerated by a per-document index. |
| **A DOM you can edit** | Navigation (`Children`, `Closest`, `Matches`, `Descendants()`), attribute and class editing, `AppendChild`/`InsertBefore`/`Remove`/`ReplaceWith`/`CloneNode`, URL resolution against `<base href>`, readable-text extraction and HTML-to-Markdown conversion. |
| **Streaming** | A DOM-free pull parser, an `IAsyncEnumerable<Node>` view, and `HtmlLoader.LoadAsync(url)` with decompression and a response-size cap. |
| **Built for throughput** | `ReadOnlySpan<char>` tokenizer, BCL-vectorized scanning (`IndexOf`/`SearchValues`), interned names, one-buffer attribute storage, arena allocation with opt-in node pooling. Tree walks are iterative, so 100,000-level-deep input cannot overflow the stack. |

## Usage

### Parsing bytes, streams and URLs

```csharp
// Raw bytes: the encoding is detected from the BOM / <meta charset>.
// If an HTTP header declared a charset, pass it: it outranks <meta>, but not a BOM.
using var fromBytes = new HtmlParser(bytes);
var doc = fromBytes.Parse();
Console.WriteLine(fromBytes.DetectedEncoding?.WebName);

// One-shot helpers.
var fromString = HtmlParser.Parse("<p>hi</p>");
var fromSpan   = HtmlParser.Parse(bytes);
var withHeader = HtmlParser.Parse(bytes, EncodingDetector.GetEncoding("windows-1256"));
var fromStream = HtmlParser.Parse(File.OpenRead("page.html"));

// Straight from a URL (HTTP/HTTPS only, 32 MiB default cap, compressed responses handled).
// The Content-Type charset is honoured and page.BaseUri is the final URL after redirects.
var page = await HtmlLoader.LoadAsync("https://example.com/");
var custom = await HtmlLoader.LoadAsync(
    new Uri("https://example.com/"),
    new HtmlLoadOptions { MaxResponseBytes = 4 * 1024 * 1024, Timeout = TimeSpan.FromSeconds(15), AllowAutoRedirect = true, Headers = { ["User-Agent"] = "my-bot/1.0" } });
```

### Queries and serialization

```csharp
var article = document.QuerySelector("article");
var links   = article?.QuerySelectorAll("a[href]");   // descendants only, never `article` itself

string text  = article!.TextContent;
string inner = article.InnerHtml;
string outer = article.OuterHtml;
string all   = HtmlSerializer.Serialize(document);

article.InnerHtml = "<h2>New</h2><p>Replaced content</p>";       // parsed as the element's content, like innerHTML
var cells = HtmlParser.ParseFragment("<td>1<td>2", "tr");          // detached nodes, parsed for a <tr> context
```

Values straight from a selector, as in Scrapy and Parsel:

```csharp
var links  = document.QueryValues("a::attr(href)");     // the href of every link that has one
var parts  = document.QueryValues("h1::text");          // the text nodes directly inside each h1
string? price = document.QueryValue(".price");          // the first match's whole text, or null
```

`ParseFragment` and the `InnerHtml` setter follow the standard fragment algorithm: the context decides how the markup is read, so bare `<td>` cells are valid in a `tr`, `textarea`/`script` content stays text, and `svg` parses SVG elements.

Text and attribute values are entity-escaped on output; `script`, `style`, `xmp`, `iframe`, `noembed`, `noframes` and `plaintext` content is written verbatim (`noscript` content is markup, because the parser works with scripting off, so its text is escaped).

`HtmlSerializerOptions` changes the output, and a `TextWriter` overload writes large documents in chunks instead of one big string:

```csharp
string pretty = HtmlSerializer.Serialize(document, HtmlSerializerOptions.Pretty);     // indented
string small  = HtmlSerializer.Serialize(document, HtmlSerializerOptions.Minified);   // no comments, fewer quotes
var custom = new HtmlSerializerOptions { Indent = true, IndentChars = "\t", OmitComments = true };

using var file = new StreamWriter("page.html");
HtmlSerializer.Serialize(document, file, HtmlSerializerOptions.Pretty);
await HtmlSerializer.SerializeAsync(document, response.Writer);                       // for writers that need async
```

Indentation only goes where whitespace carries no meaning (between block elements; never inside `pre`, `textarea`, `script`, inline elements or SVG), so the pretty output parses back to the same tree. The minified output parses to the same elements and text, without the comments.

### Navigating and editing the DOM

```csharp
var card = document.QuerySelector(".card")!;

string id = card.Id;                                   // attribute shortcuts
bool featured = card.HasClass("featured");
foreach (var child in card.Children) { }               // element-only navigation (also FirstElementChild, ParentElement…)
Element? section = card.Closest("section");
bool hasImage = card.Matches("div.card:has(> img)");

card.SetAttribute("data-seen", "1");
card.AddClass("read");
card.RemoveAttribute("style");

var note = document.CreateElement("p");
note.SetTextContent("Checked by NkkinParser");
card.AppendChild(note);
card.QuerySelector("script")?.Remove();

var copy = (Element)card.CloneNode();       // deep copy, detached
string html = card.OuterHtml;               // serialize the edited tree
```

The DOM standard's shortcuts are there too, under their browser names:

```csharp
Element? search = document.GetElementById("search");
var featured = document.GetElementsByClassName("card featured");   // every class must match
var rows = table.GetElementsByTagName("tr");

card.Append(document.CreateElement("hr"), document.CreateTextNode("end"));   // also Prepend, ReplaceChildren
card.Before(banner);                                                         // also After, ReplaceWith(a, b, c)
row.InsertAdjacentHtml(AdjacentPosition.AfterEnd, "<tr><td>new</td></tr>");  // parsed in the row's context
card.ToggleClass("open");
card.QuerySelector("b")?.Wrap(document.CreateElement("mark"));
card.QuerySelector("font")?.Unwrap();                                        // keep the children, drop the tag
card.Normalize();                                                            // merge adjacent text nodes
```

Edits keep the tree valid: inserting a node into itself or its own descendant throws, and a moved node is detached from its old position first. Queries see edits immediately; a `DocumentIndex` built before an edit does not, so build a new one afterwards.

### Links and readable text

```csharp
document.BaseUri = new Uri("https://example.com/news/");      // HtmlLoader sets this for you
Uri? next = document.QuerySelector("a.next")?.ResolveUrl();     // honours <base href>
Uri? image = document.QuerySelector("img")?.ResolveUrl("src");

string text = document.QuerySelector("article")!.ToPlainText();
// Paragraphs and headings are separated by blank lines, list items and divs by line breaks,
// table cells by tabs; script/style/template/noscript are skipped and <pre> is kept verbatim.
```

`TextContent` stays the raw concatenation of every text node, as in the DOM standard.

### HTML to Markdown

```csharp
using NkkinParser.Markdown; // for MarkdownOptions

string md = document.QuerySelector("article")!.ToMarkdown();
// # Title
//
// Some **bold** text with a [link](https://example.com/news/next) and `code`.
//
// - nested
//   - lists
//
// ```csharp
// var x = 1;
// ```

string compact = document.ToMarkdown(new MarkdownOptions { BulletMarker = '*', ResolveUrls = false });
```

`ToMarkdown()` writes CommonMark with GitHub's pipe tables, `~~strikethrough~~` and `[x]` task lists: headings, paragraphs, block quotes, nested lists, fenced code blocks (the language comes from a `language-*` class), emphasis, links and images (made absolute against `<base href>`). Text that would read as Markdown syntax (`1.`, `#`, `*`, `[`…) is escaped, so the output renders back to the same text. Scripts, styles, templates, form controls and media are left out, a link around a heading (a card) links the heading, and an icon link without text uses its `aria-label`. On the 18-page corpus it runs about 60 times faster than ReverseMarkdown with 1% of the memory (15 ms and 10 MB against 949 ms and 1 GB); on a generated article it is 2.9 times faster with a quarter of the allocations.

### Repeated queries: index the document

```csharp
var index = new NkkinParser.Indexing.DocumentIndex(document);   // one walk: ids, classes, tags

// Build the index once per document and reuse it. Selectors are compiled once and cached.
var cards = document.QuerySelectorAll("div.card > a[href], #search", index);
```

### XPath 1.0

```csharp
using NkkinParser.XPath;   // XPathExpression, XPathValue (the extension methods live in NkkinParser)

var links  = document.SelectNodes("//a[@href]");                    // ImmutableArray<Node>, document order
var first  = document.SelectSingleNode("//h1");
var hrefs  = document.SelectValues("//li[has-class('item')]/a/@href"); // attribute values, text()...
double n   = document.EvaluateXPath("count(//tr[td])").AsNumber();
var cheap  = XPathExpression.Compile("//li[@data-price < $max]")    // compile once, pass variables
               .SelectElements(document, new Dictionary<string, object?> { ["max"] = 10 });
```

The whole XPath 1.0 language: all axes, predicates, unions, variables and the core function library, checked against `System.Xml`'s engine in the tests. It works on the HTML DOM directly, with the method names HtmlAgilityPack uses: names match case-insensitively (`//DIV`), an attribute result is reported as its element in `SelectNodes` (use `SelectValues` for the values), `svg:`/`math:` prefixes select foreign elements, and `ends-with`, `lower-case`, `upper-case` and `has-class` are added for HTML. Template content is inert, as for CSS queries. Expressions are cached process-wide like selectors.

### Streaming

```csharp
// No DOM: a forward-only reader over the token stream (ref struct, near-zero allocation).
var reader = new NkkinPullParser(html);
while (reader.Read())
{
    if (reader.CurrentType == NodeType.Element && reader.TryGetAttribute("href", out var href))
        Console.WriteLine($"{reader.CurrentName.ToString()} -> {href}");
    else if (reader.CurrentType == NodeType.Text)
        Console.Write(reader.GetDecodedText());
}

// Lazily enumerate nodes from a stream; honours cancellation.
await foreach (var node in HtmlParser.ParseAsync(stream, cancellationToken))
{
    if (node is Element { TagName: "a" } a) Console.WriteLine(a.Attributes.Get("href"));
}
```

`ParseAsync` reads and parses the whole document first, then yields nodes lazily (yielding the thread every 1024 nodes): it is for interleaving and backpressure, not for lower memory.

### CSS queries on the token stream

```csharp
// Answers a selector straight from the HTML text: only the open elements are kept, no DOM is built.
var hrefs = HtmlStreamQuery.SelectAttributeValues(html, "a[href]", "href"); // read from the start tags
int rows  = HtmlStreamQuery.Count(html, "table.prices tr");
var price = HtmlStreamQuery.QuerySelector(html, "#product .price");          // stops reading at the first match
var cards = HtmlStreamQuery.QuerySelectorAll(html, "div.card");              // detached elements with their subtrees
var links = HtmlStreamQuery.QueryValues(html, "a::attr(href)");               // Scrapy-style values, no DOM built

// Callback form: the source slice and the attributes of each match, nothing parsed unless you ask.
HtmlStreamQuery.ForEach(html, "article h2 > a", m =>
{
    Console.WriteLine($"{m.GetAttribute("href")}: {m.OuterHtml.Length} chars");
    return true;                                                             // false stops reading
});
// All HtmlStreamQuery methods also accept ReadOnlySpan<byte> directly (with encoding auto-detection).
```

The tree is followed with the usual HTML rules (implied `html`/`head`/`body`/`tbody`/`tr`, auto-closing `p`/`li`/cells/options, void elements, inline SVG and MathML, inert templates) and checked against the full parser in the tests; badly misnested markup (formatting tags crossing blocks, content foster-parented out of tables) can still match differently. Selectors that need content after the element (`:has()`, `:empty`, `:last-child`, `:only-child`, `:nth-last-child()`, `:last-of-type`, `:only-of-type`, `:contains()`, `:placeholder-shown`, `:dir()`, `:default`) throw `NotSupportedException`. On a 5,000-block page, listing the links takes 3.1 ms and 76 KB against 38 ms and 20 MB for HtmlAgilityPack (parse + XPath) and 37 ms and 10 MB for AngleSharp, and finding one element near the top takes 14 µs.

### Sanitizing untrusted HTML

```csharp
using NkkinParser.Sanitization;

string safe = HtmlSanitizer.SanitizeHtml(userComment);      // default allow-lists, shared instance

var sanitizer = new HtmlSanitizer
{
    BaseUri = new Uri("https://site.test/"),
    AllowDataImages = true,
    AllowDataAttributes = true,                             // allow data-* attributes
    AllowAriaAttributes = true                              // allow aria-* attributes
};
sanitizer.AllowedTags.Remove("img");                        // every list is an editable set
sanitizer.AllowedAttributes.Add("data-id");
sanitizer.AllowedSchemes.Add("ftp");
string cleaned = sanitizer.Sanitize(html);                  // configure once, then share across threads
sanitizer.SanitizeChildren(document.Body!);                 // or clean a parsed tree in place
```

Allow-list based and safe by default: formatting, structure, tables, links and images are kept; script, style, iframes, objects, forms, `<svg>`/`<math>`, comments and every `on*` attribute go; URLs must be relative or use `http`, `https`, `mailto` or `tel` (checked the way browsers read them, after entities, tabs and control characters); `style` keeps only listed properties whose values load nothing (no `url()`, `expression()`, escapes or comments); `target` links get `rel="noopener noreferrer"`. The input goes through the same HTML5 parser, and the output is checked to parse back to the same tree, so mutation XSS through misnested markup cannot slip a second meaning past it. The tests run 85 known XSS vectors (OWASP, html5sec, mutation XSS) and 35,000 random tag soups. With default settings it is about 3.4 times faster than Ganss.Xss HtmlSanitizer and allocates a quarter of the memory.

### Forms

```csharp
var search = document.ExtractForms().First(f => f.Id == "search");
Uri? action = search.Action;                               // resolved, like links
string? query = search["q"]?.Value;                        // fields with kind, type, value, options, checked/disabled
var pairs = search.GetSubmission(new Dictionary<string, string?> { ["q"] = "blue boots" }, submitter: "go");
string body = search.ToUrlEncoded();                       // a=1&b=x+y, ready to POST
Uri? next = search.GetRequestUri();                        // for a GET form: the action with the query filled in
```

`GetSubmission` follows the browser's rules, like Scrapy's `FormRequest.from_response`: named, enabled controls only; checkboxes and radios when checked; the selected options of a select (its first enabled option when none is selected); buttons only for the submitter you name; controls outside the form that point at it with `form="id"` included, and `datalist` contents left out. Values you pass replace the page's, and new names go at the end.

### Reader view: the main article

```csharp
Article? article = document.ExtractArticle();          // null when the page has no text to speak of
if (article is not null)
{
    Console.WriteLine(article.Title);                   // "Floods close the valley road" (site name removed)
    Console.WriteLine(article.Byline);                  // "By Sam Rivera"
    string text = article.Text;                         // readable text, also .Html and .ToMarkdown()
    Element content = article.Content;                  // a cleaned copy: the document itself is unchanged
}
```

`ExtractArticle` finds the main content the way reader views do, with the scoring approach of Arc90's and Mozilla's Readability: paragraphs score by length and commas and pass their score to their containers, class and id names that sound like content or boilerplate weigh the score, link-heavy blocks lose it, and the best container is kept with the siblings that score close to it. Navigation, sidebars, footers, comments, share buttons, forms, scripts and hidden elements go; `<pre>` blocks, figures and data tables stay. Links and images get absolute URLs. `ArticleOptions` sets the minimum text length, URL resolution and whether to keep `class`/`id`. With parsing included, it runs 5–7.5× faster than SmartReader (a C# port of Readability.js on AngleSharp) with a sixth of the allocations: 0.15 ms against 1.13 ms on a generated news page, 31 ms against 159 ms on the 18-page corpus (`ArticleBenchmark`), and it finds the same words on the documentation pages.

### Extracting tables, links and metadata

```csharp
using NkkinParser.Extraction;

foreach (var table in document.ExtractTables())          // rowspan/colspan expanded into a full grid
{
    Console.WriteLine(string.Join(" | ", table.Headers)); // from thead, or leading rows of <th>
    foreach (var row in table.ToDictionaries()) Console.WriteLine(row["Price"]);
    File.WriteAllText("table.csv", table.ToCsv());
}

foreach (var link in document.ExtractLinks())             // a/area, absolute via <base href> and BaseUri
    if (!link.IsNoFollow && link.IsExternalTo(document.BaseUri!)) Console.WriteLine($"{link.Text} -> {link.Url}");

var images = document.ExtractImages();                    // src, srcset candidates, alt, width/height

var meta = document.ExtractMetadata();
Console.WriteLine($"{meta.Title} | {meta.Description} | {meta.CanonicalUrl} | {meta.Image}");
string? card = meta.Twitter.GetValueOrDefault("twitter:card");
var product = meta.FindJsonLd("Product").FirstOrDefault(); // JSON-LD, @graph and nested objects searched
```

`PageMetadata` falls back the way crawlers do (title from `<title>`, then `og:title`, then `twitter:title`; description from the `description` meta, then Open Graph, then Twitter) and also gives the language, charset, author, keywords, robots, published and modified dates, icons, RSS/Atom feeds, `hreflang` alternates and every `og:*` value. JSON-LD blocks that are not valid JSON are skipped.

### Object pooling for parse loops

```csharp
foreach (var html in pages)
{
    using var parser = new HtmlParser(html, enableNodePooling: true);
    var doc = parser.Parse();
    Process(doc);            // the tree must NOT be used after the parser is disposed
}
```

Pooling is off by default because disposal hands the node objects to a later parse.

### SVG, MathML and templates

```csharp
var path = document.QuerySelector("svg path");
Console.WriteLine(path!.Namespace);                                            // Svg
Console.WriteLine(document.QuerySelector("svg")!.Attributes.Get("viewBox"));   // case preserved

var template = document.QuerySelector("template")!;
Console.WriteLine(template.IsTemplate);            // true
var inside = template.QuerySelectorAll("li");      // template content is reachable from the template itself
```

## Supported CSS selectors

| Kind | Supported |
|---|---|
| Simple | type, universal `*`, `#id`, `.class` |
| Attributes | `[attr]`, `[attr=val]`, `[attr~=val]`, `[attr\|=val]`, `[attr^=val]`, `[attr$=val]`, `[attr*=val]`, `[attr!=val]`, and the flags `[attr=val i]` (case-insensitive) and `[attr=val s]` (case-sensitive). As in browsers, the values of HTML's case-insensitive attributes (`type`, `lang`, `dir`, `rel`, `method`, ...) compare case-insensitively on HTML elements unless `s` is given |
| Combinators | descendant (space), `>`, `+`, `~` |
| Lists | `a, b, c` |
| Structural pseudo-classes | `:first-child`, `:last-child`, `:only-child`, `:nth-child(an+b)`, `:nth-child(an+b of S)`, `:nth-last-child(an+b [of S])`, `:first-of-type`, `:last-of-type`, `:only-of-type`, `:nth-of-type(an+b)`, `:nth-last-of-type(an+b)`, `:empty`, `:root`, `:scope` |
| Logical | `:not(a, b)`, `:is(a, b)`, `:where(a, b)` (also `:matches()`), and relational `:has(> a, + b, ~ c, d e)` |
| Form state | `:checked`, `:disabled`, `:enabled` (including disabled fieldsets and optgroups), `:required`, `:optional`, `:read-only`, `:read-write`, `:placeholder-shown` |
| Form state (more) | `:default` (checked boxes, selected options, a form's first submit button), `:in-range`, `:out-of-range` (number, range and date-like inputs against `min`/`max`) |
| Links | `:link`, `:any-link` |
| Language and direction | `:lang(en, "*-CH")` (nearest `lang`/`xml:lang`, RFC 4647 extended filtering), `:dir(ltr\|rtl)` (nearest `dir`; `auto` reads the text) |
| Elements | `:heading`, `:heading(1, 2)`, `:open` (`details`/`dialog` with `open`), `:defined` (all but custom elements, since no script defines them) |
| Text (extension) | `:contains("text")`: elements whose text contains the string, case-sensitive, as in jQuery |
| Escapes | CSS escapes in names: `.md\:flex`, `.w-1\/2`, `#\31 23` |

A pseudo-class the engine does not implement (`:hover`, `:focus`, …) matches **nothing**; it never silently matches everything. Tag-name matching is case-insensitive. Class and id selectors compare as in browsers: exactly in a document with `<!DOCTYPE html>`, and ASCII case-insensitively in a quirks-mode document (no DOCTYPE or an old one, which includes most snippets parsed without one). `GetElementsByClassName` and `DocumentIndex` class lookups follow the same rule; `ClassList`, `HasClass`, `AddClass`, `RemoveClass` and `ToggleClass` compare exactly, as `classList` does. Form-state pseudo-classes read the markup (there is no live form state), so `:checked` means "has the `checked` attribute". `:has(> a)`, `:has(+ a)` and `:has(~ a)` look only at the children or the following siblings; other `:has()` arguments scan the subtree for every element they are tested on, so put a cheap compound in front of them (`li:has(a)` rather than `:has(a)`) on big documents.

## How the DOM behaves

The tree follows the HTML standard closely, with a few deliberate choices:

- **Implied structure.** `<p>x</p>` becomes `html > head + body > p`, exactly as in a browser, so `QuerySelector("body")` always works.
- **Whitespace.** Text is collapsed, and trimmed at block boundaries. One space is kept between inline elements, so `Hello <b>world</b>` reads `Hello world`. `pre`, `listing`, `textarea`, `script` and `style` are left verbatim.
- **Templates are inert.** As in a browser, `<template>` content is skipped by document-level queries, by `DocumentIndex` and by an ancestor's `TextContent`. Query the template element itself, or read its `InnerHtml`, to reach it.
- **Comments and doctypes** hold only their data or name, not the `<!--` / `<!DOCTYPE` delimiters. A doctype keeps its `PublicId` and `SystemId`, which decide quirks mode.
- **Processing instructions.** `<?target data?>` becomes a `ProcessingInstruction` node, as the current HTML standard specifies (an `xml` or `xml-stylesheet` target stays a comment).
- **Frameset and plaintext.** A `<frameset>` document has a `frameset` element instead of a body, so `Document.Body` is `null` there; everything after `<plaintext>` is text.
- **Truncated markup.** A tag still open at end of input is dropped, as browsers do, instead of swallowing the rest of the document.
- **Untrusted input is a supported case.** Deep nesting, thousands of distinct tag names, and huge attribute values are covered by regression tests.

## Performance

### Real pages

`RealPageBenchmark` parses a folder of real pages (set `NKKIN_CORPUS`) with each library, inside the timed method, in four ways: parse a string, parse raw bytes (charset detection included), parse and run 17 typical scraping selectors, and parse and serialize. `RealPageStreamingBenchmark` compares NkkinParser's pull tokenizer with HtmlKit's tokenizer, the closest maintained .NET equivalent. Fetch pages with `tools/fetch-corpus.sh` (pages are third-party content and are never committed), then:

```bash
NKKIN_CORPUS=~/nkkin-corpus dotnet run -c Release --project NkkinParser.Benchmarks -- --filter "*RealPage*"
NKKIN_CORPUS=~/nkkin-corpus dotnet run -c Release --project NkkinParser.Benchmarks -- alloc    # GC.GetAllocatedBytesForCurrentThread cross-check
NKKIN_CORPUS=~/nkkin-corpus dotnet run -c Release --project NkkinParser.Benchmarks -- verify   # selector counts per library
```

The figures below come from one run (`--inProcess --warmupCount 3 --iterationCount 10`) on a 4-core Intel Xeon at 2.3 GHz, .NET 10.0.16, AngleSharp 1.11.1, HtmlAgilityPack 1.13.1 (queries through Fizzler 1.2.1) and HtmlKit 1.3.0. The corpus was 29 pages, 5.9 MB in total, from 3 KB to 1.7 MB: documentation pages from Apache, Git, PostgreSQL, Python, Django, SQLite and jQuery, plus the Kotlin home page. Each operation processes the whole corpus once. Times moved by 10–30% between runs on this shared machine, so compare the ratios. The allocation column was cross-checked with `GC.GetAllocatedBytesForCurrentThread` (the `alloc` mode); BenchmarkDotNet once reported 3.3 GB for AngleSharp's parse + serialize, which the cross-check puts at 89 MB.

| Operation (whole corpus) | AngleSharp | HtmlAgilityPack | **NkkinParser** |
|---|---:|---:|---:|
| Parse a string | 149 ms / 65.3 MB | 254 ms / 132.3 MB | **51 ms / 33.5 MB** |
| Parse bytes (with charset detection) | 179 ms / 82.8 MB | 246 ms / 155.8 MB | **57 ms / 45.1 MB** |
| Parse + 17 selectors | 235 ms / 67.1 MB | 1,089 ms / 617.0 MB | **106 ms / 35.8 MB** |
| Parse + serialize | 155 ms / 89.0 MB | 335 ms / 204.7 MB | **79 ms / 44.9 MB** |

| Tokenize only | HtmlKit | **NkkinParser pull parser** |
|---|---:|---:|
| Whole corpus, every tag and attribute read | 39 ms / 60.9 MB | **17 ms / 7.1 MB** |

What the performance work changed, measured in the same session on the same corpus (the new tree builder without it → with it): parse 55 → 51 ms and 45.0 → 33.5 MB, parse bytes 68 → 57 ms and 56.6 → 45.1 MB, parse + selectors 136 → 106 ms and 47.3 → 35.8 MB, parse + serialize 95 → 79 ms and 56.5 → 44.9 MB. The output did not change: the serialized tree, text and selector counts are identical on every corpus page and on 4,000 random documents and fragments.

Where the others are ahead:

- **Whitespace.** Both now build the standard's tree for every html5lib case, but NkkinParser collapses whitespace in ordinary text by design, so text nodes differ from a browser's where whitespace matters.
- **DOM and CSS completeness.** AngleSharp offers a full W3C DOM, CSSOM and optional scripting. NkkinParser is a parser and selector engine only.
- **Source fidelity.** HtmlAgilityPack keeps the original markup (attribute quoting, whitespace, unclosed tags) and is built for editing it in place; NkkinParser builds a browser-style tree and collapses whitespace in ordinary text.
- On this corpus every library returns the same selector counts, except HtmlAgilityPack for `p` and `div p` (it builds a few paragraphs differently).

**A browser for reference.** `tools/BrowserBaseline` (optional, not in the solution) times Chromium's own parser on the same pages through Playwright and checks that its selector counts agree with NkkinParser page by page. It measures a different category (a C++ engine, timed inside the page), so it is a reference point, not part of the table.

### Synthetic documents

The older suite measures generated documents. These figures are from 3.1.0, typical of 3–4 short runs (`--job short`, N=3) on an Intel Core i3-8100, .NET 10, AngleSharp 1.8.2 and HtmlAgilityPack 1.13.0; compare the ratios, not the absolute times.

```bash
dotnet run -c Release --project NkkinParser.Benchmarks/NkkinParser.Benchmarks.csproj -- --filter "*ParsingBenchmark*"
# also: *SelectorBenchmark*  *StreamingBenchmark*  *AttributeParsingBenchmark*
```

**Parsing** (`ParsingBenchmark`: three documents of ~10 KB / 100 KB / 1 MB per operation):

| Method | Mean | Allocated |
|---|---:|---:|
| AngleSharp – parse only | 110 ms | 40.2 MB |
| HtmlAgilityPack – parse only | 134 ms | 78.7 MB |
| **NkkinParser – parse only** | **41 ms** | **20.7 MB** |
| AngleSharp – parse + traverse | 125 ms | 42.3 MB |
| HtmlAgilityPack – parse + traverse | 146 ms | 78.7 MB |
| **NkkinParser – parse + traverse** | **39 ms** | **20.7 MB** |
| AngleSharp – parse + serialize | 240 ms | 60.3 MB |
| HtmlAgilityPack – parse + serialize | 200 ms | 101.9 MB |
| **NkkinParser – parse + serialize** | **50 ms** | **25–33 MB** |

**CSS selectors** (`SelectorBenchmark`: `"a[href], div, span.class-name, #search"` on a pre-parsed 5,000-element document, 6,002 matches):

| Method | Mean | Allocated |
|---|---:|---:|
| AngleSharp | 0.70 ms | 128 KB |
| **NkkinParser** (with `DocumentIndex`) | **0.36 ms** | **51 KB** |
| HtmlAgilityPack (XPath) | 312 ms | 4,977 KB |

**Streaming** (`StreamingBenchmark`: a 10,000-element document):

| Method | Mean | Allocated |
|---|---:|---:|
| NkkinParser – sync `Parse` | 17 ms | 10.4 MB |
| NkkinParser – async `ParseAsync` | 21 ms | 14.4 MB |

Notes on the numbers:

- **BenchmarkDotNet's allocation column was unreliable on the synthetic suite** in its default out-of-process mode (92 MB, 245 MB or nothing for rows whose GC counts were unchanged), so those figures were confirmed with `GC.GetAllocatedBytesForCurrentThread`. Parse + serialize varies between about 25 MB and 33 MB depending on how warm the shared `ArrayPool` is.
- **The selector benchmark once looked 2,000,000× faster than AngleSharp** because comma-separated selector lists were not parsed as lists and the query matched almost nothing. That bug is fixed, and `SelectorCountTests` now asserts the benchmark query returns the expected 6,002 matches.
- `ParseAsync` is not a low-latency or low-allocation path; use it for interleaving and backpressure.

## How it is verified

| Check | Result | Run it |
|---|---|---|
| **Unit and regression tests** (tokenizer, tree construction, selectors, entities, encodings, streaming, DOM editing) | 441 test cases | `dotnet test -c Release` |
| **html5lib tree-construction cases** (from web-platform-tests) | 100%: all 1,740 document cases and all 206 fragment cases (3.1.0 passed 896 of the 957 cases it ran, with frameset, plaintext, processing instructions and doctype identifiers skipped) | `scripts/fetch-html5lib.sh <dir>`, then `HTML5LIB_DIR=<dir> dotnet test`. CI enforces floors of 99% for both. |
| **Real pages vs AngleSharp** | 28 pages: identical body text, identical results for 840 selector checks, tree links intact, serialize→reparse stable | `tools/fetch-corpus.sh <dir>`, then `dotnet run -c Release --project tools/CorpusCheck -- <dir>` |
| **Seeded fuzzing** | no hangs, exceptions or corrupt trees; serialize→reparse reaches a fixed point, except trees the standard itself builds with an `<a>` or `<nobr>` nested in another across a `<table>`, which no serializer can round-trip | runs in `dotnet test`; set `FUZZ_SEED` / `FUZZ_ITER` to fuzz harder |

The conformance run compares tree structure only and normalises text whitespace, because collapsing whitespace is a deliberate difference. Every data file runs; only the `#script-on` variants are skipped, because the parser works with scripting disabled (so `<noscript>` content is parsed as markup, as in the `#script-off` variants).

## Limitations

- **Not a full browser engine.** No scripting, no CSS cascade, no layout. The parser behaves like a browser with scripting disabled.
- **Some standard trees cannot round-trip.** The standard builds a few trees that no serializer can write back exactly, such as a formatting element nested in another of the same name across an open `<table>` or `<select>`, or anything after `<plaintext>`.
- **CSS coverage** is the selector set listed above: no user-action pseudo-classes (`:hover`, `:focus`), no pseudo-elements, no namespace prefixes, and form state comes from attributes only.
- **Pooling contract.** With `enableNodePooling: true`, do not read the tree after disposing the parser.

## Development

```bash
dotnet build -c Release
dotnet test  -c Release
```

Always build, test and benchmark in `Release`: the vectorized and allocation-sensitive paths are meaningless in `Debug`.

| Path | Contents |
|---|---|
| `NkkinParser/` | the library |
| `NkkinParser.Tests/` | xUnit tests, the fuzz test and the opt-in html5lib run |
| `NkkinParser.Benchmarks/` | BenchmarkDotNet suite vs AngleSharp and HtmlAgilityPack |
| `tools/CorpusCheck/` | real-page comparison against AngleSharp (not in the solution) |
| `scripts/`, `tools/fetch-corpus.sh` | data download helpers for the conformance and corpus checks |
| `NkkinParser.EnhancedDemo/` | standalone demos (not in the solution) |

See [CHANGELOG.md](CHANGELOG.md) for what changed between versions.

## Contributing

Issues and pull requests are welcome; [CONTRIBUTING.md](CONTRIBUTING.md) explains how to build, test and benchmark a change.

## License

[MIT](LICENSE).
