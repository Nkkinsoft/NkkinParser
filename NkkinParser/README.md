# NkkinParser

**A fast, low-allocation HTML5 parser and CSS selector engine for .NET 10 and .NET 11.** No dependencies; trim- and Native-AOT-compatible.

NkkinParser builds the same DOM a browser would from messy real-world HTML, then lets you query it with CSS selectors. On the project's benchmarks it parses about **2.7× faster than AngleSharp and 3.3× faster than HtmlAgilityPack** with roughly half of AngleSharp's allocations, and it matches AngleSharp's results on 28 real pages (identical body text, identical results for 840 selector checks).

## Install

```bash
dotnet add package NkkinParser
```

Targets `net10.0` and `net11.0`. `QuerySelectorAll` returns `ImmutableArray<Element>` (use `.Length`).

Coming from another library? The migration guides map each call: [from HtmlAgilityPack](https://github.com/Nkkinsoft/NkkinParser/blob/main/docs/migrating-from-htmlagilitypack.md) (with an XPath-to-CSS table) and [from AngleSharp](https://github.com/Nkkinsoft/NkkinParser/blob/main/docs/migrating-from-anglesharp.md).

## Quick start

```csharp
using NkkinParser;

var document = HtmlParser.Parse(html);

foreach (var link in document.QuerySelectorAll("a[href]"))
    Console.WriteLine($"{link.TextContent} -> {link.ResolveUrl()}");

Console.WriteLine(document.Title);
Console.WriteLine(document.QuerySelector("article")?.ToPlainText());

// Selectors Level 4 and a DOM you can edit.
foreach (var card in document.QuerySelectorAll("div.card:has(> img):not(:is(.ad, .promo))"))
{
    card.AddClass("seen");
    card.QuerySelector("script")?.Remove();
}
```

More entry points:

```csharp
using var fromBytes = new HtmlParser(bytes);                      // encoding detected from BOM / <meta charset>
var arabic     = HtmlParser.Parse(bytes, EncodingDetector.GetEncoding("windows-1256")); // HTTP charset wins over <meta>
var fromStream = HtmlParser.Parse(File.OpenRead("page.html"));
var fromUrl    = await HtmlLoader.LoadAsync("https://example.com/");   // HTTP/HTTPS, compressed, size-capped, header charset, BaseUri set

var index = new NkkinParser.Indexing.DocumentIndex(document);     // build once, reuse for many queries
var cards = document.QuerySelectorAll("div.card > a[href], #search", index);

string html2 = element.OuterHtml;                                 // also InnerHtml, TextContent
element.InnerHtml = "<b>new</b> content";                         // fragment parsing, like innerHTML
var cells = HtmlParser.ParseFragment("<td>1<td>2", "tr");         // detached nodes for a <tr> context
```

XPath 1.0, with HtmlAgilityPack's method names:

```csharp
var rows  = document.SelectNodes("//table[@id='prices']//tr[td]");
var hrefs = document.SelectValues("//a[starts-with(@href, 'https')]/@href");
double n  = document.EvaluateXPath("count(//img[not(@alt)])").AsNumber();
```

CSS queries straight from the text, without building a DOM:

```csharp
var hrefs = HtmlStreamQuery.SelectAttributeValues(html, "a[href]", "href");
var price = HtmlStreamQuery.QuerySelector(html, "#product .price");   // stops at the first match
```

Cleaning untrusted HTML (allow-lists, safe by default):

```csharp
string safe = NkkinParser.Sanitization.HtmlSanitizer.SanitizeHtml(userComment);
```

Tables, links and page metadata:

```csharp
var rows  = document.ExtractTables()[0].ToDictionaries();   // rowspan/colspan expanded
var links = document.ExtractLinks();                        // absolute URLs and link text
var meta  = document.ExtractMetadata();                     // title, description, Open Graph, Twitter, JSON-LD
```

Streaming without a DOM:

```csharp
var reader = new NkkinPullParser(html);
while (reader.Read())
    if (reader.CurrentType == NodeType.Element && reader.TryGetAttribute("href", out var href)) Console.WriteLine(href);

await foreach (var node in HtmlParser.ParseAsync(stream, cancellationToken)) { /* lazily yielded nodes */ }
```

## Features

- **Browser-like tree construction:** implied `html`/`head`/`body`, the WHATWG adoption agency algorithm, tables with foster-parenting and implied `tbody`/`tr`, `<template>`, auto-closing `p`/`li`/`dt`/`dd`/headings/`option`/ruby, scope-aware end tags, and correct raw-text handling for `script`, `style`, `title`, `textarea`, `iframe`, `xmp`.
- **Inline SVG and MathML:** `Element.Namespace`, camelCase names kept (`viewBox`, `foreignObject`), `/>` honoured.
- **All 2,231 HTML named entities**, legacy names without a semicolon, and the attribute ambiguity rule.
- **Encoding detection** from the BOM, the HTTP charset and `<meta charset>`, in browser order; `latin1`/`iso-8859-1`/`ascii` decode as windows-1252, as in browsers.
- **Selectors:** type, `*`, `#id`, `.class` (with CSS escapes such as `.md\:flex`), all attribute operators (with `i`), combinators (` `, `>`, `+`, `~`), lists, `:is()`, `:where()`, `:has()`, `:not()`, `:scope`, `:first-child`, `:last-child`, `:only-child`, `:nth-child(An+B [of S])`, `:nth-last-child()`, the `-of-type` family, `:empty`, `:root`, `:checked`, `:disabled`, `:enabled`, `:required`, `:optional`, `:read-only`, `:read-write`, `:placeholder-shown`, `:link`/`:any-link`, and the jQuery-style `:contains("text")`. Unsupported pseudo-classes match nothing.
- **XPath 1.0:** every axis, predicates, unions, variables and the core function library (checked against `System.Xml`), plus `ends-with`, `lower-case`, `upper-case` and `has-class`; `SelectNodes`, `SelectSingleNode`, `SelectElements`, `SelectValues`, `EvaluateXPath` and `XPathExpression.Compile`.
- **CSS queries on the token stream:** `HtmlStreamQuery` (`QuerySelectorAll`, `QuerySelector`, `Count`, `SelectAttributeValues`, `ForEach`) keeps only the open elements, so it runs in a few dozen KB whatever the page size and stops at the first match when asked.
- **HTML sanitizer:** `HtmlSanitizer` keeps allowed tags, attributes, URL schemes and CSS properties and drops everything else (script, event handlers, `javascript:` URLs, `url()` in styles, `<svg>`/`<math>`), with output checked to reparse to the same tree.
- **Scrapy-style values:** `QueryValues("a::attr(href)")`, `QueryValues("h1::text")` and `QueryValue(...)` return strings straight from a CSS selector, also without a DOM through `HtmlStreamQuery.QueryValues`.
- **Scrapy-style values:** `QueryValues("a::attr(href)")`, `QueryValues("h1::text")` and `QueryValue(...)` return strings straight from a CSS selector.
- **Forms:** `ExtractForms()` reads each form's action, method and fields, and `GetSubmission`/`ToUrlEncoded` build what a browser would submit (with your values and submit button).
- **Reader view:** `document.ExtractArticle()` returns the main article (title, byline, excerpt, cleaned content as HTML, text or Markdown) without navigation, sidebars, comments and footers, with Readability-style scoring.
- **Extraction:** `ExtractTables` (grid with `rowspan`/`colspan`, headers, `ToDictionaries`, `ToCsv`), `ExtractLinks` and `ExtractImages` (absolute URLs, `rel`, `srcset`), and `ExtractMetadata` (title, description, canonical, Open Graph, Twitter, feeds, icons, JSON-LD with `FindJsonLd`).
- **DOM API:** `Id`, `ClassList`, `GetAttribute`/`SetAttribute`/`RemoveAttribute`, `AddClass`/`RemoveClass`, `Children`, `Closest`, `Matches`, `Descendants()`, `AppendChild`/`InsertBefore`/`Remove`/`ReplaceWith`/`CloneNode`, the DOM standard's `GetElementById`/`GetElementsByTagName`/`GetElementsByClassName`, `Append`/`Prepend`/`Before`/`After`/`ReplaceChildren`, `InsertAdjacentHtml`/`InsertAdjacentElement`/`InsertAdjacentText`, `ToggleClass`, `Wrap`/`Unwrap`, `SetOuterHtml` and `Normalize`, `Document.Title`/`Head`/`Body`/`CreateElement`, `ResolveUrl()` (honours `<base href>`), `ToPlainText()`, and `ToMarkdown()` (CommonMark with GitHub tables, task lists and strikethrough).
- **Output options:** `HtmlSerializer.Serialize(node, HtmlSerializerOptions.Pretty)` (indented, parses back to the same tree), `HtmlSerializerOptions.Minified`, and `Serialize(node, TextWriter)` / `SerializeAsync` to write large documents in chunks.
- **Robust on untrusted input:** iterative tree walks (100,000-level nesting is fine), bounded selector cache, response-size cap in `HtmlLoader`, seeded fuzz tests.
- **Opt-in node pooling** (`new HtmlParser(html, enableNodePooling: true)`) for parse loops; do not read the tree after disposing the parser in that mode.

## How the DOM behaves

- `<p>x</p>` becomes `html > head + body > p`, so `QuerySelector("body")` always works.
- Text is whitespace-collapsed and trimmed at block boundaries, keeping one space between inline elements (`Hello <b>world</b>` reads `Hello world`); `pre`, `listing`, `textarea`, `script` and `style` are verbatim.
- `<template>` content is inert, as in a browser: document-level queries, `DocumentIndex` and an ancestor's `TextContent` skip it. Query the template element itself (`Element.IsTemplate`) to reach it.
- Comment and doctype nodes hold only their data or name, not the delimiters; doctypes keep their public and system identifiers.
- `<?target data?>` becomes a `ProcessingInstruction` node, a `<frameset>` document has no body, and everything after `<plaintext>` is text.
- A tag still open at the end of the input is dropped.

## Performance

One BenchmarkDotNet run on 29 real pages (5.9 MB of documentation and product pages), whole corpus per operation, on a 4-core Intel Xeon, .NET 10, AngleSharp 1.11.1, HtmlAgilityPack 1.13.1. Compare the ratios; absolute times vary by machine and between runs.

| Operation | AngleSharp | HtmlAgilityPack | NkkinParser |
|---|---:|---:|---:|
| Parse | 149 ms / 65 MB | 254 ms / 132 MB | **51 ms / 34 MB** |
| Parse + 17 CSS selectors | 235 ms / 67 MB | 1,089 ms / 617 MB | **106 ms / 36 MB** |
| Parse + serialize | 155 ms / 89 MB | 335 ms / 205 MB | **79 ms / 45 MB** |

AngleSharp is still the fuller DOM (and keeps whitespace exactly), and HtmlAgilityPack keeps the original markup for in-place editing. Methodology, the synthetic suite, tokenizer numbers and reproduction steps are in the [repository README](https://github.com/Nkkinsoft/NkkinParser#performance).

## Verification

441 unit-test cases, seeded fuzzing, all 1,740 html5lib tree-construction cases and all 206 fragment cases, and a real-page comparison against AngleSharp. See [How it is verified](https://github.com/Nkkinsoft/NkkinParser#how-it-is-verified).

## Limitations

Not a browser engine (no scripting, CSS cascade or layout; it parses like a browser with scripting disabled); no user-action pseudo-classes (`:hover`, `:focus`) or pseudo-elements.

## Links

- [Full README](https://github.com/Nkkinsoft/NkkinParser#readme)
- [Changelog](https://github.com/Nkkinsoft/NkkinParser/blob/main/CHANGELOG.md), including the breaking changes in 2.0.0
- Migration guides: [from HtmlAgilityPack](https://github.com/Nkkinsoft/NkkinParser/blob/main/docs/migrating-from-htmlagilitypack.md), [from AngleSharp](https://github.com/Nkkinsoft/NkkinParser/blob/main/docs/migrating-from-anglesharp.md)

MIT licensed.
