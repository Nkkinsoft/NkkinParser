# Changelog

This project follows [Semantic Versioning](https://semver.org/). There were no tagged releases before this one, so the entry below covers everything since the original 1.0.0 code base.

## 4.3.0

Class and id matching now follows browsers. No API changes, but some queries return different elements, hence a minor version.

### Changed

- Class selectors (`.foo`) and id selectors (`#foo`) compare exactly in a no-quirks document (one with `<!DOCTYPE html>`) and ASCII case-insensitively in a quirks-mode document (no DOCTYPE or an old one, which includes most snippets parsed without one), as browsers do. Before, class selectors always ignored case and id selectors never did. In a `<!DOCTYPE html>` page, `.Active` no longer matches `class="active"`; in a page without a DOCTYPE, `#Main` now matches `id="main"`. Elements outside any document are in no-quirks mode.
- `GetElementsByClassName` and `DocumentIndex.GetByClass` follow the same rule. `DocumentIndex.TryGetById` and `GetElementById` compare exactly in either mode, as `getElementById` does.
- `ClassList`, `HasClass`, `AddClass`, `RemoveClass` and `ToggleClass` compare exactly, as `classList` does: `HasClass("Card")` is false for `class="card"`, and `ClassList` keeps `Foo` and `foo` as two classes. XPath's `has-class()` uses `HasClass`.
- The streaming query (`HtmlStreamQuery`) follows the mode the DOCTYPE at the start of the input sets.

### Fixed

- **Sanitizer & loader**: `HtmlSanitizer` now blocks mixed-slash protocol-relative URLs (`/\`, `\/`) in addition to `\\`; `HtmlLoader` no longer false-positives on Cloudflare body markers for `200 OK` responses when `cf-mitigated: challenge` is absent.
- **Encoding & tree builder**: `EncodingDetector` uses WHATWG attribute scanning for `<meta>` tags (fixing stray quotes in unquoted attributes) and WHATWG `content` charset extraction; `<selectedcontent>` display-size checks handle `size="0"`, `size="+2"`, and integer overflow.
- **Selectors Level 4**: `:nth-child(An+B of S)` accepts non-whitespace selector delimiters after `of` (`of.item`, `of[attr]`), `:is()`/`:where()` are forgiving, `:has()` is unforgiving, and `:lang()`/`:dir()`/`:heading()` reject invalid or empty arguments; `<bdi dir="">` defaults to `auto` and `dir="auto"` skips `<script>`, `<style>`, `<textarea>`, `<bdi>`, `<template>`, and nested elements with valid `dir`; `:default` honors empty `form=""` and first-element ID ownership; `:in-range`/`:out-of-range` validate numeric and date/time bounds properly.
- **XPath 1.0**: fixed IEEE 754 double-rounding in `round()`, tiny-double decimal underflow in `string()`, Unicode scalar-value indexing in `string-length()`/`substring()`/`translate()`, and `DateTime`/`char` `$variable` conversion.
- **Extraction & streaming**: `PageMetadata` skips empty meta tags when falling back (including invalid primary dates) and parses spaced `charset = ...`; `ArticleExtractor` strips `!important` on `display: none` / `visibility: hidden`; `HtmlForm` honors disabled selected `<option>` in single-choice `<select>` and first-element form ID ownership; `ExtractImages` preserves relative `srcset`-only images without `BaseUri`; `HtmlStreamQuery` tracks `<fieldset disabled>` legends accurately and switches tokenizer state on `<plaintext>`.

### Performance

- Queries read the document's mode once. `Element.Matches` and `Closest` look it up only when a class or id differs from the selector in ASCII case alone, so single matches cost what they did in 4.2.2.
- Zero-allocation iterative `dir="auto"` walk, scoped `:default` search when a `<form>` has no `id`, immediate-sibling fast path for `:has(+ a b)`, persistent `MatchContext` and earlier `::text` exit in `HtmlStreamQuery`, zero-alloc early-exit XPath `id()`, per-evaluation `$variable` caching, and single-pass sorting for large multi-branch XPath unions.

## 4.2.2

- Follow-up selector conformance: ASCII-only folding for case-insensitive attribute matches (including explicit `i` and the HTML defaults). Non-ASCII characters remain exact, and substring recovery after a Unicode false hit is linear and allocation-free for short patterns.

Fixes and speed-ups on top of 4.2.1, with no API changes.

### Fixed

- Attribute selectors compare the values of the attributes HTML lists as case-insensitive (`type`, `lang`, `dir`, `rel`, `method`, `target`, `align`, ...) ASCII case-insensitively on HTML elements, as browsers do: `input[type=checkbox]` matches `type="Checkbox"` and `[lang|=en]` matches `lang="EN-gb"`. An explicit `s` flag keeps the comparison case-sensitive; other attributes and SVG/MathML elements are unchanged.
- The `<meta charset>` prescan of byte input skips other tags with their attributes, as the standard's prescan does, so `<div title="<meta charset=iso-8859-2>">` no longer picks the encoding.

### Performance

- The whitespace pass after parsing keeps the content before the current node as it walks and reuses one look-ahead for a whole run of space-only text nodes, instead of searching backwards and forwards from every text node. Long runs of spaces at a block edge were quadratic: 20,000 `<span> </span> ` took 4.8 s and now take 4 ms, 20,000 nested `<i> ` 2.4 s → 4 ms; the sanitizer, which parses its input, gains the same. The tree is unchanged (checked against 4.2.1 on 163,000 inputs, each parsed as a document and as a fragment).
- XPath sorts a large result into document order by walking the first node's tree and looks for other trees only when nodes are left over, instead of walking from every node up to its root: `//*[last()]` on 5,000 nested tables 296 ms → 2.7 ms. Ordinary pages are unchanged.
- Indexed selector lists (`QuerySelectorAll(".a, .b", index)`) collect each branch's matches in document order and sort them on their integer positions, instead of a set plus a comparison sort that looked both positions up for every comparison: 414 µs → 68 µs on a 2,000-card page, with less memory. A list or selector with nothing to look up in the index (`[href]`, `*`) walks the document directly (176 µs → 124 µs).
- `ScalingBenchmark` covers these cases.

## 4.2.1

Fixes and speed-ups on top of 4.2.0, with no API changes.

### Fixed

- `DocumentIndex` refreshes its immutable lookup snapshot after a document's tree, element tag, ID or class changes, including direct edits through `Element.Attributes`. Indexes remain reusable across edits, and concurrent reads of an unchanged document are safe.
- Invalid selector tokens and missing attribute operands no longer silently match valid prefixes; explicit case-sensitive attribute flags are supported.
- The opt-in managed pool recycles only resettable built-in DOM nodes, never arbitrary caller objects. Returning nodes reserves a bounded pool slot atomically and releases arena tracking references on disposal.
- Attribute selectors resolve CSS escapes in attribute names and unquoted values, so `[xlink\:href]`, `[data-x\:y]` and `[data-v=a\:b]` match.

### Performance

- Unfiltered `:nth-child()`, `:nth-last-child()`, `:nth-of-type()` and `:nth-last-of-type()` queries reuse a bounded, query-local sibling cursor instead of repeatedly walking wide sibling lists from scratch. Ordinary selectors keep their existing no-cursor path; single-element and filtered position checks retain their direct fallback.
- Sibling lists of up to 32 nodes are counted directly, so positional selectors on ordinary pages cost what they did in 4.2.0 while wide lists keep the cursor.
- Edits look for an index to invalidate only when an up-to-date index lists the edited element, and then once per round of edits. Changing `id`/`class`, renaming, inserting or removing elements in an unindexed or already-stale document no longer walks to the root each time, which made bulk edits quadratic on deep trees (20,000 nested elements: 733 ms → 37 ms unindexed, 1,395 ms → 52 ms indexed).
- `ExtractArticle` hands each removed block's totals to its nearest enclosing block instead of subtracting them from every ancestor, which made conditional cleaning quadratic in depth (20,000 nested elements with no paragraph: about 24 s → 0.26 s). Output is unchanged.

## 4.2.0

Adds to the 4.1.0 API without breaking changes, hardens parser/selector/XPath/sanitizer/loader edge cases, and reduces allocations across indexing, selectors, XPath, extraction, and streaming.

### Added

- **Pre-compiled selector overloads**: `QuerySelector`, `QuerySelectorAll`, `Matches`, and `Closest` on `Document` and `Element` now accept a `CompiledSelector` directly to skip selector cache lookups in tight loops.
- **Sanitizer `data-*` and `aria-*` allow toggles**: `HtmlSanitizer.AllowDataAttributes` and `HtmlSanitizer.AllowAriaAttributes`.
- **Loader timeout and redirect control**: `HtmlLoadOptions.Timeout` and `HtmlLoadOptions.AllowAutoRedirect`.
- **UTF-8 byte-span streaming queries**: `HtmlStreamQuery` adds `ReadOnlySpan<byte>` overloads for `QuerySelectorAll`, `QuerySelector`, `Count`, `SelectAttributeValues`, `QueryValues`, `QueryValue`, and `ForEach` (auto-detecting encoding).
- **`Document.IsQuirksMode`**: exposes whether the parsed document is in quirks mode and propagates it into `Element.InnerHtml` and `InsertAdjacentHtml`.

### Changed

- **Faster indexed selector lists and class indexing**: `DocumentIndex` builds with `GetAlternateLookup<ReadOnlySpan<char>>()` (zero string allocations for seen classes) and records pre-order ranks so multi-branch indexed queries sort in O(k log k) with an O(1) single-hit fast path and rarest-class candidate selection.
- **Faster XPath NodeSet comparisons**: relational `<`, `<=`, `>`, `>=` comparisons between node-sets now run in O(N + M) via min/max bounds instead of O(N × M).
- **Shared CLOCK cache & short-circuit value queries**: `XPathExpression` and `QueryValueExtensions` share a bounded CLOCK-eviction cache; `QueryValue` on both the DOM and `HtmlStreamQuery` stops at the first match.
- **Lower-allocation parsing and extraction**: BOM stripping skips preamble bytes before decoding (no double full-document string copy); `DoctypeIsFullQuirks` runs without allocating an `HtmlParser`/`ArenaAllocator`/`Document`; foreign attribute adjustment, sanitizer attribute walks, form encoding, and article hidden-style checks avoid intermediate allocations.

### Fixed

- **Parser, tokenizer & encoding**: removed unpinned `Unsafe.AsPointer` SIMD load in `HtmlEntityDecoder`; fixed `EncodingDetector` out-of-range slice when `<meta>` sits past the midpoint of the prescan window and skipped HTML comments during prescan; fixed `<!--!>` / `<!---!>` premature comment termination and leading-`=` attribute names in `HtmlTokenizer`; decoded RCDATA (`<title>`, `<textarea>`) entities in `NkkinPullParser`; guarded `StringInterner` capacity overflow and `ArenaAllocator.AllocateManaged` after disposal.
- **DOM, serializer & plain text**: fixed closing tags on foreign elements with HTML void names (e.g. `<svg><link>x</link></svg>`) and leading `\r`/`\r\n` round-tripping on `<pre>`/`<textarea>`/`<listing>`; skipped non-HTML `<script>`/`<style>` in `ToPlainText()`; required an element parent for `InsertAdjacentText`.
- **Selectors & XPath**: eliminated unbounded `stackalloc` in `:nth-*` parsing and added a 64-level nesting limit; fixed invalid `:nth-*` formulas (`2n+abc`), empty `:not()`, multiple `#id#id2`, escaped characters in quoted attribute values, empty `[a^=""]`/`[a$=""]`/`[a*=""]`, `int.MinValue % -1` overflow, and disabled `<input type="range">` matching `:in-range`; implemented XPath `processing-instruction()` matching, fixed `normalize-space()` tab/newline handling, fixed nested `<template>` traversal, and added a 64-level recursion guard in `XPathParser`.
- **Sanitizer, loader, extraction, Markdown & streaming**: added WHATWG `srcset` parsing (preserving commas inside `data:` and CDN URLs); blocked backslash protocol-relative URLs (`\\evil.com`), fixed `target=""` and `<form target>` tabnabbing hardening, and allowed nested `calc(...)` / quoted font names in safe CSS values; disabled shared static `HttpClient` cookies and tightened Cloudflare detection in `HtmlLoader`; fixed `rowspan="0"` quadratic blowup in `HtmlTable`, single-choice `<select>` / non-submit button handling in `HtmlForm`, `http-equiv="content-type"` parsing in `PageMetadata`, nested `<a>` card-link corruption in `MarkdownConverter`, and `<head>` attribute preservation / `:dir()` & `:default` rejection in `HtmlStreamQuery`.

## 4.1.0

Adds to the 4.0.0 API without changing it; the default output of every existing method is unchanged except for the two escaping fixes below.

### Added

- **Value queries on the token stream** (`HtmlStreamQuery.QueryValues`, `QueryValue`): the same `::text` / `::attr(name)` selectors as `QueryValues`, read straight from the text without building a DOM; `::attr()` reads the start tags only. They return the same values as the DOM version on the 18-page corpus (162 of 162 checks).
- **Forms** (`ExtractForms()`, `Element.ReadForm()`, `NkkinParser.Extraction.HtmlForm`): each form's resolved action URL, method, encoding type and fields (kind, type, value, options, checked, disabled, required), including controls outside the form that name it with `form="id"`. `GetSubmission(values, submitter)` builds the name/value pairs a browser would submit, like Scrapy's `FormRequest.from_response`, with your values replacing the page's; `ToUrlEncoded` and `GetRequestUri` turn them into a request body or a GET URL.
- **Scrapy-style value queries** (`QueryValues`, `QueryValue` on documents and elements): a CSS selector that ends in `::attr(name)` returns attribute values and one that ends in `::text` returns the text nodes directly inside each match, as in Scrapy and Parsel (`"a::attr(href)"`, `"h1::text"`, `"h1 *::text"`). Without a pseudo-element each match's whole text is returned. A bare `::text` or `::attr(x)` reads the node itself.
- **More pseudo-classes**: `:lang()` (RFC 4647 extended filtering, so `*-CH` works), `:dir()`, `:default`, `:in-range`, `:out-of-range`, `:open`, `:heading` / `:heading(levels)` and `:defined`. Like the other state pseudo-classes they read the markup: `:default` finds a form's first submit button through the `form` attribute too, and `:dir(auto)` looks at the first strong character of the text. New `PseudoClassType` members are added at the end.
- **Reader view (`document.ExtractArticle()`)**: the page's main content without navigation, sidebars, footers, comments, share buttons, forms and hidden elements, with its title (site name removed), byline, excerpt, site name, language and publication time (`NkkinParser.Extraction.Article`, `ArticleOptions`). It uses the scoring approach of Arc90's and Mozilla's Readability, in several passes that keep more of the page when a pass finds too little text; the result is a cleaned copy with absolute URLs, available as HTML, plain text or Markdown. Parse and extraction together take 0.15 ms on a generated news page and 31 ms on the 18-page corpus, against 1.13 ms and 159 ms for SmartReader (a C# port of Readability.js on AngleSharp): about 5–7.5× faster with a sixth of the allocations, and the same words found on the documentation pages.
- **Serializer options and writer output.** `HtmlSerializerOptions` adds indented output (`Indent`, `IndentChars`, `NewLine`; preset `HtmlSerializerOptions.Pretty`) and smaller output (`OmitComments`, `OmitEmptyAttributeValues`, `OmitAttributeQuotes`; preset `HtmlSerializerOptions.Minified`). Line breaks go only where the parser drops whitespace, so the pretty output parses back to the same tree, and the minified output to the same tree without comments; both are checked on 250,000 random documents and the real-page corpus. `HtmlSerializer.Serialize(node, TextWriter, ...)` and `SerializeAsync` write in 16K-character chunks instead of building one string. On a 2,000-card page and on the 18-page corpus the pretty output takes 2.0–2.9 ms against 7.6–10.6 ms for AngleSharp's `PrettyMarkupFormatter` (about 3.7–3.9× faster, an eighth of the allocations), the minified output 1.6–2.5 ms against 7.2–11.9 ms for its `MinifyMarkupFormatter`, and writing to a `TextWriter` 0.9–1.2 ms with 66–131 KB allocated, against 1.6–1.9 ms for AngleSharp, 1.4 ms and 0.8–2.1 MB for HtmlAgilityPack's `WriteTo`, and 887 KB–2 MB for building the string. The default output is unchanged in content, speed and allocations.

### Changed

- **Faster selector lists and `:has()`.** Each branch of a list is skipped with one tag-name compare when its subject tag differs, and `:has(> x)`, `:has(+ x)` and `:has(~ x)` check only the children or following siblings instead of walking subtrees. On a 2,000-card page: `h1, h2, h3, h4, h5, h6` 1.6–2.1 → 0.5–0.8 ms, `div p, li a, td code, h2` 1.4–2.0 → 0.8–1.1 ms, `:has(> img)` 3.8–4.1 → 0.9–1.4 ms, `div:has(> img)` 1.3–1.5 → 0.5–0.8 ms, `h2:has(~ p)` 0.9–1.0 → 0.5–0.6 ms; results are unchanged.

### Fixed

- **Text inside an SVG `<script>` or `<style>` is escaped on output.** Only the HTML elements of those names are raw text; inside `<svg>` they hold ordinary text, so `a &lt; b` there was written as `a < b` and could reparse as markup.
- **Text inside `<noscript>` is escaped on output.** It was written verbatim, as a browser with scripting on would, but the parser works with scripting off, where `<noscript>` holds markup: `a &lt;i&gt; b` there reparsed as an `<i>` element.

## 4.0.0

Tree construction rewritten as the HTML standard's insertion modes. The parser now builds the same tree as the standard for every html5lib case: 1,740 of 1,740 document cases and 206 of 206 fragment cases, up from 896 of 957 and 115 of 125 (and the run no longer skips frameset, plaintext, processing instructions, doctype identifiers, ruby, namespaces or the new `<select>` rules). Also adds XPath 1.0, CSS token-stream queries (`HtmlStreamQuery`), an allow-list HTML sanitizer, extraction helpers, HTML-to-Markdown (`ToMarkdown`), DOM standard lookup/editing shortcuts, and faster text handling with ~30% less latency and ~19% lower allocations on top of the 4.0 tree builder improvements.

### Upgrading from 3.x

No public API was removed (package validation checks this against 3.1.0), but the tree changes where the parser now follows the standard:

- `<?...>` markup is a `ProcessingInstruction` node, not a `Comment`.
- A document without a doctype is in quirks mode, so a `<table>` no longer closes an open `<p>`. Add `<!DOCTYPE html>` for standards mode.
- A frameset document has no `<body>`: `Document.Body` is `null`.
- Comments after `</body>` and `</html>` are no longer appended to the body.
- `<select>` content is parsed as ordinary markup, and `<noscript>` in the head as markup.

### Added

- **HTML to Markdown** (`node.ToMarkdown(options)`, `NkkinParser.Markdown.MarkdownOptions`): CommonMark with GitHub's pipe tables (alignment from `align` or `text-align`, `colspan` padded, `|` escaped), `~~strikethrough~~` and `[x]` task lists. Headings, paragraphs, block quotes, nested and numbered lists (`start`, `value`, a list placed directly in a list is indented under the item before it), fenced code blocks with the language from a `language-*`/`lang-*` class, inline code, emphasis, links and images resolved against `<base href>`. Markdown syntax in text is escaped, empty formatting writes nothing, a link around a heading links the heading, and icon links fall back to their `aria-label`. Checked by rendering the output back with Markdig: the text matches the original on 18 real pages and 3,000 random documents (apart from GitHub's `\|` inside code in table cells). About 60 times faster than ReverseMarkdown on the real-page corpus (15 ms and 10 MB against 949 ms and 1 GB) and 2.9 times faster with a quarter of the allocations on a generated article (`MarkdownBenchmark`).
- **The DOM standard's lookups and editing shortcuts**, under their browser names: `Document.GetElementById`, `GetElementsByTagName` and `GetElementsByClassName` (on documents and elements, returning `ImmutableArray<Element>` like `QuerySelectorAll`); `Append`, `Prepend`, `ReplaceChildren`, `Before`, `After` and `ReplaceWith` taking several nodes; `Element.InsertAdjacentHtml`, `InsertAdjacentElement` and `InsertAdjacentText` with a new `AdjacentPosition` enum (HTML is parsed in the right context, so `<td>` works next to a cell); `SetOuterHtml`, `ToggleClass`, `Wrap`, `Unwrap` and `Normalize`. The edits check every node before moving any, and the lookups skip template content like the other document walks. On a 5,000-card document the lookups take 0.17–0.27 ms against 0.44–0.59 ms for AngleSharp's (about 2–3× faster) and 1.1–7.1 ms for HtmlAgilityPack's XPath equivalents, and `GetElementsByClassName` is about a third faster than the same `QuerySelectorAll`; on the 18-page corpus they return the same elements as the matching selectors in all 1,260 checks.

- **Real-page benchmarks** (`RealPageBenchmark`, `RealPageStreamingBenchmark`): parse, parse bytes, parse + selectors and parse + serialize against AngleSharp, HtmlAgilityPack (with Fizzler) and HtmlKit's tokenizer, on a corpus named by `NKKIN_CORPUS`. The benchmark app also has `alloc` (allocation cross-check) and `verify` (selector counts per library) modes.
- **`tools/BrowserBaseline`**: an optional Playwright tool that times Chromium's parser on the same pages and compares its selector counts with NkkinParser's.
- **`ProcessingInstruction` node** (`NodeType.ProcessingInstruction`, with `Target` and `Data`): `<?php echo 1 ?>` is now a processing instruction, as the current standard specifies; it serializes as `<?target data?>`. An `xml` or `xml-stylesheet` target stays a comment.
- **`Doctype.PublicId` and `Doctype.SystemId`**: the legacy identifiers are kept and serialized, and they decide quirks mode as in browsers.
- **Frameset documents**: `<frameset>`, `<frame>` and `<noframes>` build the frameset tree (such a document has no `<body>`, so `Document.Body` is `null`).
- **`<plaintext>`**: everything after it is text.
- **`<selectedcontent>`**: a single-choice `<select>` copies its selected option's content into its `<selectedcontent>` element, as browsers do.
- **XPath 1.0** (`NkkinParser.XPath`): `SelectNodes`, `SelectSingleNode`, `SelectElements`, `SelectValues` and `EvaluateXPath` on any node, and `XPathExpression.Compile` for reuse and `$variables`. All 13 axes, predicates, unions and the 27 core functions, checked against `System.Xml`'s engine; names match case-insensitively as in HTML, `svg:`/`math:` prefixes select foreign elements, and `ends-with`, `lower-case`, `upper-case` and `has-class` are added. On the selector benchmark document it runs 2 to 20 times faster than HtmlAgilityPack's `SelectNodes` and allocates less.
- **CSS queries on the token stream** (`HtmlStreamQuery`): `QuerySelectorAll`, `QuerySelector`, `Count`, `SelectAttributeValues` and `ForEach` answer a selector straight from the HTML text, keeping only the open elements (and earlier siblings when the selector needs them). Results match the full parser on well-formed pages; selectors that need later content throw `NotSupportedException`. Listing a page's links runs about 12 times faster than HtmlAgilityPack and AngleSharp with 76 KB allocated, and `QuerySelector` stops reading at its match.
- **HTML sanitizer** (`NkkinParser.Sanitization.HtmlSanitizer`): allow-list cleaning of untrusted HTML, safe by default (no script, event handlers, unsafe URL schemes, `url()`/`expression()` in styles, `<svg>`/`<math>`, forms or comments), with editable tag, attribute, scheme and CSS property sets, `BaseUri`, `AllowDataImages`, `rel="noopener noreferrer"` on new-window links and `SanitizeChildren` for a parsed tree. The output is re-checked until it parses back to the same tree. Tested against 85 known XSS vectors and random tag soup; about 3.4 times faster than Ganss.Xss HtmlSanitizer.
- **Extraction helpers** (`NkkinParser.Extraction`): `ExtractTables`/`ReadTable` read a table into a grid with `rowspan`/`colspan` expanded (per row group, `rowspan=0` included), headers from `thead` or leading `th` rows, `ToDictionaries` and `ToCsv`; `ExtractLinks` and `ExtractImages` give absolute URLs (resolved once against `<base href>`/`BaseUri`), link text, `rel`/`IsNoFollow`/`IsExternalTo` and `srcset` candidates; `ExtractMetadata` reads title, description, canonical URL, language, charset, author, keywords, robots, dates, icons, feeds, `hreflang` alternates, Open Graph, Twitter cards, other meta and JSON-LD (`FindJsonLd` searches `@graph` and nested objects).

### Changed

- **Parsing is about 30% faster and allocates about 19% less on real pages** (beyond the 20–26% reduction already gained in the new tree builder: 18 pages, 985 KB, steady state: 6.5–6.8 → 4.4–5.4 ms and 5,546 → 4,471 KB per pass; `NkkinParser_Parse` at 4.37 MB vs 9.57 MB for AngleSharp and 12.21 MB for HtmlAgilityPack). Body text is decoded and collapsed straight from the tokenizer's span into one stack or pooled buffer, and collapsing copies whole runs between whitespace instead of one character at a time.
- **Parsing allocates 20–26% less and runs 7–22% faster on real pages** (29 pages, 5.9 MB, against the new tree builder without these changes: parse 45.0 → 33.5 MB and 55 → 51 ms, parse + selectors 47.3 → 35.8 MB and 136 → 106 ms, parse + serialize 56.5 → 44.9 MB and 95 → 79 ms). Attributes are read into a reused scratch collection and stored at their exact size, an element creates its attribute collection only when something asks for it, and text is decoded and collapsed in one pass into a single string (or none, when it is already collapsed). The tree is the same as before these changes on 29 real pages and 4,000 random documents and fragments.
- **Comments and processing instructions after `</body>` or `</html>`** go where the standard puts them: inside `<html>` after `</body>`, and at the document level after `</html>` (they used to be appended to the body).
- **`<?...>` markup** was a comment node; it is now a `ProcessingInstruction` (see above). Code that looked for these as `Comment` nodes needs to check for the new type.
- **Documents without a doctype are in quirks mode**, so a `<table>` no longer closes an open `<p>` there, as in browsers. Add `<!DOCTYPE html>` for standards mode.
- **`<noscript>` in the head** is parsed as markup (the parser works with scripting disabled), so `<head><noscript><link></noscript>` keeps the link in the head.
- **Select parsing follows the 2025 update of the standard**: `<select>` content is parsed as ordinary markup, so a `<div>` or `<button>` inside a select is kept, and `<hr>` is allowed.

### Fixed

- **`&nbsp;` and other Unicode spaces are kept in text.** Only HTML whitespace (space, tab, LF, FF, CR) is collapsed now, as in browsers and AngleSharp; this also applies to `Document.Title`, `ToPlainText()` and tag-name scanning. The public `TextNormalizer.Normalize` is unchanged.
- **A space next to an inline element is no longer lost.** `<b>Note: </b>text` stays `'Note: text'`; the trim looks through inline elements and drops a space only at real block boundaries.
- `TextNormalizer.NormalizeIntoSpan` corrupted text runs of 16 or more characters.
- `HtmlTokenizer.GetAttributes` now clears the collection for a token too short to hold attributes.
- Foreign content (`<svg>`, `<math>`) inside tables, scope boundaries at MathML and SVG integration points, `<font color>` leaving SVG, and `xlink:`/`xml:` attributes only being namespaced where the standard says.
- A `<form>` directly inside a table, `<button>` closing an open button, `</br>` acting as `<br>`, whitespace and text inside tables (foster parenting of non-whitespace runs), and active formatting elements reconstructed before whitespace.
- `<basefont>`, `<bgsound>`, `<link>`, `<meta>`, `<style>`, `<script>`, `<title>`, `<template>` and `<noframes>` after `</head>` go into the head; a second doctype is ignored; `<!--x--` at the end of the input keeps the right comment text; U+0000 becomes U+FFFD in comments, processing instructions, foreign content and raw-text fragments.
- Template fragments (`ParseFragment(html, "template")`) allow nested forms, as the reference parsers do.
- **Deep nesting is linear again**: 50,000 nested `<b>` tags took about 4 s (10 s with text between them) and 20,000 nested tables about 9 s; both now take a few milliseconds.

### Known limits

- The standard still builds some trees that no serializer can round-trip: a formatting element (`<a>`, `<nobr>`) nested in another of the same name across an open `<table>` or `<select>`, and the text after `<plaintext>`. Long fuzz runs (`FUZZ_ITER=20000`) find such inputs; browsers build the same trees.

## 3.1.0

Fragment parsing, and tree construction that matches browsers in many more cases. No breaking changes: code built against 3.0.0 runs unchanged (package validation checks this against the 3.0.0 package).

### Added

- **`HtmlParser.ParseFragment(html, contextTagName = "body")`**: the standard fragment parsing algorithm (what `innerHTML` uses). The context decides how the markup is read: `"tr"` accepts bare `<td>` cells, `"tbody"` bare rows, `"select"` options, `"textarea"`/`"script"`/`"style"`/`"title"` keep everything as text, `"svg"`/`"math"` parse foreign elements. It returns detached nodes ready to insert with `AppendChild`.
- **`Element.InnerHtml` setter**: replaces the element's children with the markup parsed in that element's context, so `row.InnerHtml = "<td>1</td><td>2</td>"` and `svgGroup.InnerHtml = "<circle r='1'/>"` work as in a browser.
- The opt-in html5lib run now also checks the `#document-fragment` cases (`FragmentParsing_Conformance`, 115 of 125, floor via `HTML5LIB_FRAGMENT_MIN`).

### Fixed

- **`</template>`** now closes everything opened inside the template. Before, `<template><div><span></template><b>` left the `<div>` and `<span>` open, so the rest of the page was parsed inside the template and disappeared from document queries.
- **Table parts inside `<template>`** follow the template insertion modes: the first tag decides whether the content is a table, a table body, a row or a column group, so `<template><tr></tr><td>` gets its implied row, stray `<tbody>`/`<caption>` tags are ignored where browsers ignore them, and content written between table parts stays inside the template instead of being moved to the body.
- **Column groups**: `<table><colgroup><col><colgroup><col><col>` produced empty column groups and moved the columns around; a `<col>` after a section, row or cell now starts a new column group, and text inside `<colgroup>` is foster-parented in front of the table.
- **Nested forms**: a `<form>` inside an open form is ignored, as in browsers, so its inputs keep belonging to the outer form; `</form>` closes the form without closing the elements opened inside it.
- **Nested selects**: a `<select>` inside a `<select>` closes the first one instead of nesting, and `<input>`, `<keygen>` and `<textarea>` close an open select.
- **Formatting end tags out of scope** (such as `</font>` with a `<table>` in between) are ignored instead of rearranging the table, and an `<a>` start tag drops an earlier `<a>` that it cannot close.
- **Legacy void elements**: `<basefont>`, `<bgsound>`, `<frame>` and `<keygen>` no longer take children (they also serialize without an end tag), and `<image>` becomes `<img>` outside SVG.
- **A second `<head>` start tag** is ignored; it used to copy its attributes onto the real head.
- Together these lift html5lib tree-construction conformance from 846 to 896 of 957 cases (88.4% → 93.6%). Parsing speed and allocations are unchanged.

### Known limits

- The standard itself builds some trees that no serializer can round-trip: an `<a>` or `<nobr>` nested in another of the same name across an open `<table>`. Long fuzz runs (`FUZZ_ITER=20000`) find such inputs; browsers produce the same trees.

## 3.0.0

Adds .NET 11 and changes the query result type, which is why this is a major version.

### Breaking changes

- **`QuerySelectorAll` returns `ImmutableArray<Element>`** (was `List<Element>`), for documents and elements, and `DocumentIndex.GetByClass`/`GetByTag` return `ImmutableArray<Element>` too. Use `.Length` instead of `.Count`, and `ToList()` or `ImmutableArray` methods instead of `List` methods such as `ConvertAll` or `Add`. Results can no longer be modified, which is what keeps index lookups isolated from callers.

### Added

- **`net11.0` target** next to `net10.0`, with the same API and behaviour on both. The package stays trim- and Native-AOT-compatible.
- `QuerySelectorAllAsync(selector, index, cancellationToken)`: an `IAsyncEnumerable<Element>` view of a query that yields the thread every 1,024 results.

### Fixed

- **The package required preview features.** `EnablePreviewFeatures` stamped `[RequiresPreviewFeatures]` on the assembly, so every project that referenced NkkinParser failed to compile with CA2252. It is removed (C# 15 on .NET 11 is not a preview), together with settings that had no effect in a library (`TieredCompilation*`, `JsonSerializerIsReflectionEnabledByDefault`, and `EnableHardwareIntrinsics`, which is not an MSBuild property).
- **Indexed queries threw for absent keys.** With a `DocumentIndex`, a query for an id, class or tag that is not in the document (`QuerySelectorAll(".missing", index)`) threw `InvalidOperationException` or `NullReferenceException`, and so did `GetByClass`/`GetByTag` for unknown names. They now return empty arrays.
- **Tables after foster-parented content.** `<table><p><table>` nested the second table inside the first, and `<table><div><td>` put the cell inside the `<div>`. The parser now tracks the spec's "in table" insertion mode through foster-parented elements, so the second `<table>` closes the first and cells go into the table.
- **Caption closing.** A `<td>`, `<tr>`, `<tbody>` or other table-structure start tag inside `<caption>` now closes the caption, as in browsers.
- **MathML/SVG elements named `td`, `th` or `caption`** no longer clear the enclosing cell's list of active formatting elements when they close, which used to let a later `</b>` or `</a>` rearrange the whole table.
- Together these lift html5lib tree-construction conformance from 836 to 846 of 957 cases (87.4% → 88.4%). Fuzzing seeds 7, 12345 and 2026, which used to find inputs that never reached a serialize → reparse fixed point, are now clean.

### Changed

- Query results and index lists are built with `DrainToImmutable()`, which avoids a copy when the builder is exactly full.
- The test project runs on both `net10.0` and `net11.0`, and CI installs both SDKs and packs the library.

### Known limits

- One fuzz input class remains (seed 2 at 20,000 iterations): the adoption agency algorithm can legitimately place an `<a>` directly inside `<table>`. No HTML serializer can write such a tree in a form that re-parses to the same tree, and browsers have the same limitation.

## 2.1.1

A patch release focused on correctness fixes.

### Fixed

- **Selector validation:** malformed selector lists and dangling combinators no longer match a valid prefix; commas inside quoted attribute values stay part of the value.
- **Index isolation:** queries ignore an index belonging to another document, and changing lists returned by index lookups no longer changes its internal candidates.
- **Form-state selectors:** pseudo-classes respect input-type applicability, disabled controls and inherited `contenteditable` state.
- **Encoding detection:** charset sniffing reads actual `<meta>` attributes, handles quoted `>` characters and attribute order, and ignores `<metadata>` and `data-charset` lookalikes.
- **Foreign content:** SVG/MathML markup is no longer consumed as HTML raw text; HTML integration points still use HTML raw-text rules.
- **DOM editing:** moving a root element to another document or element refreshes the source document's `DocumentElement`.
- **Plain text:** `ToPlainText()` respects preformatted and skipped-element semantics when called directly on those elements.

## 2.1.0

A feature and fix release. Nothing in the tree shape changed; the behaviour changes are listed under *Changed*.

### Added

- **Selectors Level 4:** `:is()`, `:where()` (and the old `:matches()` alias), relational `:has()` with relative selectors (`:has(> img)`, `:has(+ p)`, `:has(~ ul)`, `:has(p a)`), `:nth-child(An+B of S)` / `:nth-last-child(An+B of S)`, and `:scope` (the element in `Element.QuerySelector[All]`, `Matches` and `Closest`; the root element for document queries).
- **Form-state and link pseudo-classes**, read from the markup: `:checked`, `:disabled`, `:enabled` (including disabled fieldsets, their first legend, and disabled optgroups), `:required`, `:optional`, `:read-only`, `:read-write` (including `contenteditable`), `:placeholder-shown`, `:link`, `:any-link`.
- **`:contains("text")`**, a jQuery-style extension: case-sensitive substring match on `TextContent`.
- **CSS escapes** in type, id and class selectors (`.md\:flex`, `.w-1\/2`, `#\31 23`), and quoted or escaped `)` inside pseudo-class arguments.
- **DOM navigation:** `Node.ParentElement`, `NextElementSibling`, `PreviousElementSibling`, `OwnerDocument`, `ChildNodes`, `HasChildNodes`, `Contains`; `Element.Children`, `ChildElementCount`, `FirstElementChild`, `LastElementChild`, `Descendants()`, `Ancestors()`, `Matches(selector)`, `Closest(selector)`; `Document.Head`, `Body`, `Title`.
- **DOM editing:** `AppendChild`, `InsertBefore`, `RemoveChild`, `RemoveAllChildren`, `Remove`, `ReplaceWith`, `CloneNode(deep)` (iterative), `Document.CreateElement`/`CreateTextNode`/`CreateComment`, `Element.SetTextContent`. Invalid trees (a node inside itself, children under text) throw. `Document.DocumentElement` stays in sync.
- **Attributes:** `Element.Id` and `ClassName` (get/set), `ClassList`, `HasClass`, `AddClass`, `RemoveClass`, `GetAttribute` (null when absent), `HasAttribute`, `SetAttribute`, `RemoveAttribute`; `AttributeCollection.Set`, `Remove`, `TryGetValue` and a `[name]` indexer. Values are edited in place when they fit, and the shared value buffer is compacted after many edits.
- **URLs:** `Document.BaseUri` (set by `HtmlLoader` to the final URL after redirects), `Document.ResolveUrl(string)` and `Element.ResolveUrl(attributeName = "href")`, honouring `<base href>`.
- **Readable text:** `ToPlainText()` on any node: blocks on their own lines, blank lines after paragraphs and headings, `br` as a line break, tab-separated table cells, verbatim `pre`, and no `script`/`style`/`template`/`noscript`/head content.
- **Parsing helpers:** `HtmlParser.Parse(string)`, `HtmlParser.Parse(bytes, transportEncoding)` and the matching constructor; `EncodingDetector.GetEncoding(label)` and `EncodingDetector.Detect(bytes, transportEncoding)`.
- **Pull parser:** `GetAttributes()`, `TryGetAttribute()`, `GetDecodedText()`, `IsRawText` and `IsSelfClosing`.
- **Package icon** and repository logo (`assets/`).

### Fixed

- **`HtmlLoader` ignored the HTTP `Content-Type` charset**, so pages that declare their encoding only in the header (common for windows-1256 Arabic and windows-1251 Cyrillic sites) decoded as UTF-8 mojibake. The header now outranks `<meta charset>`, and a BOM still outranks both, as in browsers.
- **Duplicate results from indexed queries:** an element whose `class` repeated a token (`class="x x"`, or `"x X"`) was returned twice by `QuerySelectorAll(".x", index)`.
- **Serialize → reparse lost a newline** at the start of `pre`, `textarea` and `listing` content (the parser drops one leading newline, so the serializer now writes one back).
- **`<meta charset="utf-16">`** selected UTF-16 for an ASCII-compatible byte stream; per WHATWG it now means UTF-8. `x-user-defined` resolves to windows-1252.
- **Self-closing flag:** `<svg><path d=M0/>` self-closed the path, but the `/` belongs to the unquoted value (`d="M0/"`), as in browsers.
- **Pull parser:** doctypes were reported as `NodeType.None`, and `CurrentName` held a fragment of the text for text and comment tokens.

### Changed

- **Much cheaper small parses.** `ArenaAllocator` no longer allocates and zeroes a 64 KB native slab, or a 4,096-slot node-tracking array, on every construction; native slabs are created on first `Allocate<T>()` and nodes are tracked only when pooling is enabled. A tiny document went from about 37.8 KB to 5.7 KB of allocation and from about 6.8 µs to 2.3 µs per parse, and large documents parse about 5–10% faster (Stopwatch measurements on the build machine, not BenchmarkDotNet; re-run the benchmarks before quoting them).
- `HtmlSerializer` writes an extra newline after `<pre>`, `<textarea>` and `<listing>` when the content starts with one (see *Fixed*).
- `NkkinPullParser.CurrentName` is empty for text and comments and holds the doctype name for doctypes; `CurrentType` is `NodeType.Doctype` for doctypes.
- `ArenaAllocator.Allocate<T>()` throws `ObjectDisposedException` after `Dispose()`, and the constructor rejects a non-positive slab size.

### Verification at release

- 323 unit and regression tests (215 before), all passing.
- html5lib tree construction unchanged at 86.8% (831 of 957).
- Known issue, present before this release: with `FUZZ_SEED=7 FUZZ_ITER=20000`, two fuzz inputs (deep table/`select`/formatting mixes) do not reach a serialize→reparse fixed point. The default fuzz run passes.

## 2.0.0

A correctness and conformance release. It fixes several hangs, a crash and data-loss bugs, and makes the parser build the same tree a browser would. Because the **shape of the tree and the handling of whitespace changed**, code that navigated the old tree by position may need small updates (see *Breaking changes*).

### Breaking changes

- **Implied `<html>`, `<head>` and `<body>`.** `<p>x</p>` now parses to `html > head + body > p` (an empty `head` and a `body` always exist, even for empty input). Code that used `DocumentElement.FirstChild` to reach the first content element should use `QuerySelector("body")`.
- **Whitespace in text.** One collapsed space is kept next to inline elements (`Hello <b>world</b>` reads `Hello world`, it used to read `Helloworld`) and trimmed at block boundaries. Text inside `pre`, `listing` and `textarea` is now verbatim.
- **Table structure.** `<table><td>` yields `table > tbody > tr > td`; stray `tbody`/`tr`/`td` outside a table are ignored instead of being placed in the document.
- **`<template>` content is inert.** Document-level queries, `DocumentIndex` and an ancestor's `TextContent` skip it. Query the template element itself to reach the content.
- **Comment and doctype nodes** hold only their data or name (`Comment.Data`, `Doctype.Name`), not the `<!--` / `<!DOCTYPE` delimiters.
- **Encodings.** `iso-8859-1`, `latin1` and `ascii` labels decode as windows-1252, per the WHATWG spec.
- **Selectors.** A pseudo-class that is not implemented now matches nothing (it used to match everything). `Element.QuerySelector[All]` matches descendants only, never the element itself.
- **Truncated input.** A tag still open at the end of the input is dropped rather than becoming an element.
- **Entity decoder API.** `HtmlEntityDecoder.DecodeIntoSpan`'s destination parameter is now named `destination` and must be at least as long as the input; `DecodeIntoPooled` now decodes an attribute value and returns a string (it never returned a pooled buffer).

### Added

- **Inline SVG and MathML** (foreign content): `Element.Namespace` (`ElementNamespace`), camelCase tag and attribute names (`viewBox`, `foreignObject`), self-closing `<path/>`, breakout tags, integration points, CDATA.
- **`<template>` support** and `Element.IsTemplate`.
- **The full WHATWG entity table** (2,231 names), legacy names without a semicolon, the attribute-value ambiguity rule, astral and invalid numeric references (`HtmlEntityTable` is internal; `HtmlEntityDecoder.Decode(span, inAttribute)` is public).
- **Selectors:** `:only-child`, `:only-of-type`, `:empty`, `:root`, `:not(a, b)` lists, and case-insensitive `[attr=val i]`.
- **Tree construction:** the WHATWG adoption agency algorithm (inner loop, bookmark, eight rounds), scope markers for `td`/`th`/`caption`/`object`/`marquee`/`applet`/`template`, scope-aware end tags, implied `tbody`/`tr`/`colgroup`, cell and row auto-closing, nested tables, `option`/`optgroup`/`hr` inside `select`, ruby end tags, implied end tags for `li`/`dt`/`dd`/headings, script "double escape" states, `--!>` comments, `iframe`/`noembed`/`noframes`/`xmp` as raw text, `noscript` in the head.
- **Async parsing** honours cancellation, detects the encoding, and yields the thread every 1024 nodes.
- **Tooling:** seeded fuzz tests (`FUZZ_SEED`, `FUZZ_ITER`), an opt-in html5lib conformance run (`HTML5LIB_DIR`), `tools/CorpusCheck` for comparing real pages with AngleSharp, a CI workflow, and XML documentation for the whole public API.

### Fixed

- **Hangs:** text before `&` (for example `<p>a &amp; b</p>`) sent the tokenizer into an infinite loop; a document with more than 4,096 distinct tag or attribute names made `StringInterner` spin forever (a denial-of-service path on untrusted HTML).
- **Crash:** `TextContent` was recursive, so 100,000-deep nesting overflowed the stack. All tree walks are iterative now.
- **Data corruption:** attribute values larger than about 1 KB zeroed earlier values, because the backing array was returned to the pool while slices still pointed into it.
- **Data loss:** a stray `<` (`a < b`) swallowed the rest of the document; `</body>` and `</html>` dropped trailing content; a repeated `<html>` wiped its own attributes; a quote inside an attribute name swallowed the following markup; stray table tags leaked content after `</html>`.
- **Wrong trees:** `<DIV>…</div>` never closed, `<BR>` was not void, nested `<ul><li>` lists collapsed, `<p><h1>` nested the heading inside the paragraph, `<path/><path/>` nested the second path in the first.
- **Wrong output:** the serializer did not escape text, emitted comments twice and mangled doctypes.
- **Selector bugs:** `Element.QuerySelectorAll` matched the element itself, `QuerySelector` built the full list first, and `DocumentIndex` and matching disagreed on case. The comma-separated selector list `a, b` was not parsed as a list, which had made an earlier benchmark look 2,000,000× faster than it was.
- **Encoding:** windows-1252 was not decodable.

### Performance

- Parsing is about 2.7× faster than AngleSharp 1.8.2 and 3.3× faster than HtmlAgilityPack 1.13.0 on the benchmark suite, with about half of AngleSharp's allocations. Compared with 1.0.0 the parse allocation dropped from about 70 MB to about 21 MB, mainly from the attribute-storage rewrite.
- Selector queries with a `DocumentIndex` allocate about 51 KB for a 6,002-match query (the result list is pre-sized from the index and the document walk uses no stack), down from about 260 KB.
- The selector cache is bounded (512 entries) with lock-free hits and second-chance eviction; it used to be a racy FIFO that could exceed its bound.

### Verification at release

- 215 unit and regression tests.
- 86.8% (831 of 957) of the applicable html5lib tree-construction cases; CI enforces a floor of 85%.
- 28 real pages compared with AngleSharp: identical body text, identical results for 840 selector checks, stable serialize→reparse.
