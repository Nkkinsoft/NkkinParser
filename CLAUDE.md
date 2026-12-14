# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

NkkinParser is a zero-dependency, high-performance HTML5-tolerant parser and CSS selector engine for .NET 10 and .NET 11, built to outperform AngleSharp and HtmlAgilityPack via `ReadOnlySpan<char>`/unsafe hot paths, SIMD scanning, arena allocation, and compiled/cached selectors.

## Solution layout

- `NkkinParser/` — the library (`NkkinParser.csproj`, packable, multi-targets `net10.0;net11.0`, `AllowUnsafeBlocks=true`, `IsTrimmable`/`IsAotCompatible`). Never set `EnablePreviewFeatures` in it: that stamps `[RequiresPreviewFeatures]` on the assembly and every consumer fails with CA2252 (`ReleaseGuardTests` checks this). Query results and index lists are `ImmutableArray<Element>`; a missing index key must return `ImmutableArray<Element>.Empty`, never `default` (which throws on `.Length`/enumeration). `InternalsVisibleTo` grants `NkkinParser.Tests` access to internals.
- `NkkinParser.Tests/` — xUnit test suite, multi-targeted `net10.0;net11.0` (so `dotnet test` needs both SDKs; add `-f net10.0` to run one).
- `NkkinParser.Benchmarks/` — BenchmarkDotNet suite; also references AngleSharp and HtmlAgilityPack for comparison benchmarks.
- `NkkinParser.EnhancedDemo/` — standalone demo project, **not** part of `NkkinParser.sln`.
- `assets/` — logo (`nkkinparser-logo.svg` is the source; the PNGs and the README banner are renders of it) and the NuGet `icon.png` (128×128) packed via `PackageIcon`.
- `NkkinParser.sln` — includes only the library, tests, and benchmarks projects.

## Common commands

Build:
```bash
dotnet build -c Release
```

Run all tests:
```bash
dotnet test
```

Run a single test (by fully-qualified name or method name filter):
```bash
dotnet test --filter "FullyQualifiedName~ParserTests.SimpleDocument_BuildsTreeCorrectly"
dotnet test --filter "DisplayName~SelfClosingTags_AreHandled"
```

Run one test class:
```bash
dotnet test --filter "FullyQualifiedName~NkkinParser.Tests.SelectorTests"
```

Run all benchmarks:
```bash
dotnet run -c Release --project NkkinParser.Benchmarks/NkkinParser.Benchmarks.csproj -- *
```

Run a specific benchmark class:
```bash
dotnet run -c Release --project NkkinParser.Benchmarks/NkkinParser.Benchmarks.csproj -- --filter *SelectorBenchmark*
```
Benchmark artifacts land in `BenchmarkDotNet.Artifacts/results` (CSV/HTML/Markdown reports).

Always benchmark and test in `Release` — the SIMD/unsafe hot paths and allocation numbers are meaningless under `Debug`.

## Architecture

### Parsing pipeline

`HtmlLoader`/`HtmlParser` (byte[]/stream/string entry points) → `EncodingDetector` (sniffs charset from a BOM/meta tag on raw bytes) → `HtmlTokenizer` (a `ref struct` operating on `ReadOnlySpan<char>`, text/raw-text scanning via the BCL's vectorized `IndexOf`/`SearchValues` (no hand-rolled intrinsics), yields `HtmlToken`s: Text/TagStart/TagEnd/Comment/Doctype/CDATA/RawText/Eof) → `HtmlParser.Parse()` (a hand-rolled HTML5 tree-construction loop: maintains `_openElements`/`_activeFormattingElements` stacks, runs the WHATWG **adoption agency algorithm** (inner loop, bookmark, 8-round outer loop; no scope markers yet) for misnested formatting tags like `<a>`/`<b>`, does table foster-parenting, auto-closes `<p>`/`<li>`/`<dt>`/`<dd>`/headings, and merges duplicate `<head>`/`<body>` attributes per spec) → `Document`/`Element`/`Text`/`Comment`/`Doctype` node tree (`Node.cs`).

`<script>`/`<style>`/`<title>`/`<textarea>` are tokenized as raw text: the tokenizer consumes everything up to the matching closing tag without treating any of it as markup, then surfaces that content as a **separate `RawText` token** on the following `NextToken()` call (a token can't carry two spans at once, so the pending span is buffered in tokenizer state and emitted next). `HtmlParser.HandleRawText` branches on `_current.TagName`: `<script>`/`<style>` content is appended completely verbatim (no entity decoding, no whitespace normalization — script/style source must never be altered), `<textarea>` decodes entities but preserves whitespace/newlines exactly (it's literal form content), and `<title>` gets the same decode+normalize treatment as ordinary text.

Also unclosed raw-text elements at EOF still emit whatever content was consumed rather than dropping it.

For low-memory scenarios, `NkkinPullParser` (also a `ref struct`) exposes the tokenizer directly as a pull-style reader without building a DOM, and `HtmlParser.ParseAsync(stream)` reads the stream asynchronously, parses it in full (with byte-level encoding detection), then exposes a lazy pre-order `IAsyncEnumerable<Node>` that honours cancellation and yields the thread only every 1024 nodes.

### Tree shape and whitespace

The parser creates `<html>`, `<head>` and `<body>` like a browser: head-only tags (`title`, `meta`, `link`, `style`, `script`, `base`) open an implied head, anything else (or non-whitespace text) opens the body, and both exist even for empty input (`EnsureHead`/`EnsureBody`/`EnsureRoot`). Text keeps **one collapsed space at inline boundaries** (`Hello <b>world</b>` → `Hello world`); `HandleText` keeps edge spaces and `TrimBlockEdgeWhitespace` (one iterative pass at the end of `Parse`) drops the ones that land at block boundaries. Text inside `pre`/`listing` is verbatim (`_openPre`, leading newline dropped), as is `textarea`. Table handling: stray `tbody`/`tr`/`td`/… outside a table are ignored (`_openTables`), `PrepareTableStart` inserts implied `tbody`/`tr` and auto-closes sibling cells/rows, a `<table>` inside a table closes the outer one, and the active-formatting list holds `Marker` entries for `td`/`th`/`caption`/`object`/`marquee`/`applet`/`template`. End tags are scope-aware (`EndTagBlockedBy`): block closers stop at scope boundaries, table closers at `table`/`html`, and any other end tag at a special element, so `</li>` never closes an `<li>` outside the nearest list. `<template>` children stay in the tree (serialization needs them) but are **inert**: `Element.IsTemplate` makes document-level walks, `DocumentIndex` and an ancestor's `TextContent` skip them, while a query rooted at the template element reaches them. `_openTemplates` stops the implied-body logic inside a template, and each template settles into a mode with its first start tag (`_templateModes`, the spec's "stack of template insertion modes"): a bare `<tr>` makes it a table body, `<td>` a row, `<col>` a column group, a section/caption a table, anything else a body. `TableContextIndex()` (nearest HTML `table` or `template`) decides whether a table tag goes through `PrepareTableStart` or `PrepareTemplateTableStart`, and `FosterParent` appends into a template nearer than any table. `</template>` pops everything opened inside it. A `<form>` start tag is ignored while `_formElement` (the form element pointer, not set inside templates) is set, and `</form>` removes that form from wherever it is on the stack. A `<select>` inside a `<select>` closes it; `<input>`/`<keygen>`/`<textarea>` close it first. Formatting end tags (adoption agency) are ignored when the element is out of scope (`IsScopeBoundary`).

Fragment parsing (`HtmlParser.ParseFragment`, `Element.InnerHtml` setter) runs the same loop (`RunTreeConstruction`) on a scaffold: a root `<html>`, implied table structure for table contexts, and the context element. `_fragmentFloor` is the context's stack index: nothing may pop it or the scaffolding (the spec keeps the context off the stack), so `PrepareTableStart` returns false (ignore the tag) and the end-tag loop stops above it. Raw-text contexts return a single text node.

The adoption agency algorithm follows the spec (inner loop, bookmark, 8 rounds, and the "not in scope" check).

### Foreign content

Inline `<svg>`/`<math>` follow the WHATWG foreign-content rules (`ForeignContent.cs`, `HandleForeignStartTag`): elements carry `Element.Namespace` (`Html`/`Svg`/`MathMl`), `/>` self-closes them (so `<path/><path/>` are siblings), SVG tag and attribute names get their camelCase back (`foreignObject`, `viewBox` — the tokenizer lower-cases everything, `ForeignContent` restores it), the HTML breakout tags leave foreign content, and `foreignObject`/`desc`/`title` and MathML text integration points hand their children back to HTML. End tags inside foreign content match names case-insensitively. `HtmlTokenizer.AllowCData` is set by the parser only while the current element is foreign (CDATA is a real section there and a bogus comment in HTML). Tag names of foreign elements compare case-insensitively in selectors already.

### Memory model

`ArenaAllocator` backs the parser: unmanaged slab allocation (`Marshal.AllocHGlobal`, 64KB slabs, created lazily on the first `Allocate<T>()` — the parser itself never calls it, so a normal parse allocates no native memory and the finalizer stays suppressed) plus a pooled-array scheme (`AllocateManaged<T>`) for DOM node objects. By default `AllocateManaged<T>` just calls `new T()` without tracking the object (tracking every node in a 4,096-slot array used to cost ~32 KB per parse) and `Dispose()` only frees the unmanaged slabs — a whole parse's node graph is still reclaimed by the ordinary GC, not truly arena-allocated. Pass `enableNodePooling: true` to `HtmlParser`'s constructor (or `ArenaAllocator`'s) to opt into real pooling: `Dispose()` then returns this parse's `Element`/`Text`/`Comment`/`Doctype`/`Document` objects (each reset via `Node.ResetForPool()`) to a shared, process-wide pool that later parses rent from first, which is what actually cuts net allocations across repeated parse/dispose cycles. **This is opt-in and off by default** because it tightens the contract: with pooling enabled, the parsed `Document` tree must not be read after its `HtmlParser` is disposed, since disposal can hand those exact node objects to a later, unrelated parse. `StringInterner` (FNV-1a hashed, open-addressed, **grows at 50% load** — it used to be fixed-size and hang on >4096 distinct names) dedupes tag/attribute names; `InternLowercase` is what the parser uses so `<DIV>`/`CLASS=` are normalized. `AttributeCollection` keeps all values of one element in a single `char[]` addressed by (start, length) offsets — never `Memory<char>` slices or `ArrayPool` buffers, since nothing deterministically returns them and slices dangle when the buffer grows. Selector matching reads values through the allocation-free internal `TryGetSpan`. An element creates its `AttributeCollection` on first access to the public `Attributes`; internal readers (selectors, serializer, index, form state, parser) must use `Element.ReadAttributes`, which returns a shared read-only `AttributeCollection.Empty` instead of allocating, and must never write through it. The parser reads attributes into one scratch collection and copies them out with `AssignExact`. `HtmlSerializer` builds output with a stack-based iterative walk into a `ValueStringBuilder` (stackalloc-backed) to avoid recursion and intermediate allocations.

Note: `HtmlParser` implements `IDisposable` — always parse inside a `using` to release arena slabs (and, if pooling is enabled, to return nodes to the pool).

### Selectors

`CssSelectorParser.ParseList` splits a selector string on top-level commas (respecting `[...]`, `(...)`, and quotes) into one or more independent `Selector` chains (compound selectors joined by descendant/child/next-sibling/subsequent-sibling combinators) — a plain `"a, b"` selector list is a first-class case, not an edge case. `CompiledSelector` holds only this parsed, **document-independent** AST; `QuerySelectorAll(document, index)` takes the document/index as call-time parameters rather than binding to them at construction, so a single cached `CompiledSelector` is safe to reuse across different documents. `Indexing/DocumentIndex` (precomputed id/class/tag dictionaries built by one document walk) narrows candidate elements per selector branch instead of walking the whole tree when supplied — build one per document and reuse it across repeated queries. `DocumentExtensions.QuerySelector[All]` is the public entry point and transparently uses a process-wide `SelectorCache` (bounded at 512 entries, lock-free hits, second-chance/CLOCK eviction that approximates LRU) keyed on selector text so repeated calls with the same selector string skip re-parsing. Without an index, a query is one document-order walk testing every comma branch (no candidate lists or de-dupe set); `QuerySelector` stops at the first hit. `Element.QuerySelector[All]` matches descendants only, never the element itself. Pseudo-classes the engine doesn't implement match **nothing** (they used to match everything). `DocumentIndex` class/tag lookups are case-insensitive to agree with matching, and an element is listed once per key even when its class attribute repeats a token.

Matching threads a `scope` element through `MatchesInternal`/`MatchesCompound`: `null` for document queries (where `:scope` is the root), the query element for `Element.QuerySelector[All]`, `Matches` and `Closest`, and the subject element inside `:has()`. `:has()` arguments are parsed by `ParseRelativeList` into chains anchored at `:scope` (`> a` → `:scope > a`, `a` → `:scope a`), so a branch can only match inside (or after, for `+`/`~`) the element being tested; `HasRelative` walks only the subtree or the following siblings it needs. `:is`/`:where`/`:not`/`:nth-child(… of S)` keep their selector list in `PseudoClassFilter.InnerSelectors`. New `PseudoClassType` members are appended after `Unsupported` so existing numeric values never change. Form-state pseudo-classes live in `Selectors/FormState.cs` and read attributes only. `CssSelectorParser.ReadIdentifier` resolves CSS escapes, and the list/compound boundary scanners skip escapes with `SkipEscape` (a hex escape may end in one space, which must not become a descendant combinator).

### DOM API

Public editing methods (`AppendChild`, `InsertBefore`, `RemoveChild`, `Remove`, `ReplaceWith`, `CloneNode`) validate (no cycles, no children under text/comment/doctype, no document as a child) and keep `Document.DocumentElement` in sync. The parser must keep using the unchecked internals (`AppendChildUnchecked`, `InsertBeforeUnchecked`, `Detach`): the checked versions walk ancestors, which is O(depth) per append. `AttributeCollection.Set` overwrites in place when the new value fits and otherwise appends and periodically compacts the shared `char[]`. `ToPlainText()` (`PlainText.cs`) is the readable-text walk; `TextContent` stays the DOM-standard concatenation. `Document.BaseUri` + `<base href>` drive `ResolveUrl`; note that `System.Uri` reads `/path` (Unix) and `//host` as `file://` URIs, which `IsUnixPathMisread` treats as relative.

### Entities

`HtmlEntityDecoder` implements the WHATWG character-reference rules on top of `HtmlEntityTable` (generated from `entities.json`, 2231 names; a `FrozenDictionary` queried through a span alternate lookup, so decoding does not allocate per reference). Legacy names work without a semicolon (longest match), attribute values (`Decode(span, inAttribute: true)`) leave ambiguous `&copy=` alone, and numeric references handle astral code points, `0`/surrogates/out-of-range (→ U+FFFD) and the windows-1252 C1 range. Decoded text is never longer than the reference, which is why decoding writes into an input-sized buffer.

### Encoding

`EncodingDetector.Detect(ReadOnlySpan<byte>, Encoding? transportEncoding)` picks the encoding in WHATWG order — BOM, then the transport (HTTP `Content-Type`) charset, then `<meta charset>`, then UTF-8 — when parsing from raw bytes (`HtmlParser(ReadOnlySpan<byte>[, Encoding?])`), scanning the raw byte span directly rather than decoding the whole sniff window up front; string-based `HtmlParser(string)` bypasses detection entirely. A `<meta>` that names UTF-16/32 means UTF-8. `HtmlLoader` passes the header charset through `EncodingDetector.GetEncoding(label)` and sets `Document.BaseUri`.

## Working in this codebase

- Beyond the unit tests, three robustness tools exist. `tools/CorpusCheck` (not in the solution; `tools/fetch-corpus.sh <dir>` downloads ~25 real pages, which must not be committed) compares NkkinParser with AngleSharp on real pages: tree links, body text with whitespace ignored, 30 selector counts (indexed and not) and serialize→reparse stability; it returns a non-zero exit code on any difference, and it is what found that template content must be inert. `FuzzTests.cs` is seeded and runs in the normal suite (no hang, no exception, consistent parent/sibling links, and serialize→reparse reaches a fixed point); set `FUZZ_SEED`/`FUZZ_ITER` to hunt for new failures — it already found real bugs (stray table tags leaking content after `</html>`, nested tables). `Html5LibConformanceTests.cs` is opt-in: download the `.dat` files from web-platform-tests `html/syntax/parsing/resources/` into a folder and set `HTML5LIB_DIR` (plus `HTML5LIB_REPORT` for a failure dump, `HTML5LIB_MIN` for a floor). It compares tree structure only, skips frameset/plaintext/doctype-id cases and normalises text whitespace, and currently scores about 94% of the 957 applicable cases (896/957 at 3.1.0, 846 at 3.0.0; `FragmentParsing_Conformance` runs the `#document-fragment` cases through `ParseFragment`, 115/125, with its own `HTML5LIB_FRAGMENT_MIN` floor; besides the `<a>` case below, the standard also nests `<nobr>` across a `<table>`, which cannot round-trip either; the only known fixed-point failure class is the adoption agency placing `<a>` directly inside `<table>`, which no serializer can round-trip — e.g. `FUZZ_SEED=2 FUZZ_ITER=20000`) (template and svg/math included) (`scripts/fetch-html5lib.sh <dir>` downloads the data; CI runs it with `HTML5LIB_MIN=92` and `HTML5LIB_FRAGMENT_MIN=90`, so lower those floors deliberately or not at all).

- Tokenizer/parser invariants that were real bugs — keep the regression tests in `AuditRegressionTests.cs` green: text runs end only at a `<` that starts real markup (a stray `<`, as in `a < b`, and `&` stay in the text; entities are decoded later); attribute names/tag names are ASCII-lowercased; duplicate attributes keep the first; `/` ends an attribute name; raw-text end tags need no whitespace after `</` and may end in `/`; `</body>`/`</html>` never pop the stack (trailing content still belongs to the body); `<p>`/`<li>`/`<dd>`/`<dt>` implied-end-tag scans stop at scope boundaries (so nested lists survive) and `<p>` scans are skipped when `_openParagraphs == 0`. Recursion over the tree is forbidden anywhere (`TextContent`, serializer, index, selectors are all iterative) — 100k-deep input must not overflow the stack.
- `TrimBlockEdgeWhitespace` only visits the parents of text nodes registered with `TrackEdgeText` (every text created with a leading or trailing space, including pre/listing and raw text), once each and in sibling order, using `Node.TrimVisited` (it sits in padding, so it costs no memory). Any new place that creates a `Text` node with edge spaces during parsing must register it, or its spaces will not be trimmed.
- Real-page benchmarks (`RealPage*`) need `NKKIN_CORPUS`; the benchmark app's `alloc`, `verify` and `loop <Method> [seconds]` modes cross-check allocations, compare selector counts per library and run one method for a profiler. `tools/BrowserBaseline` (optional, Playwright) compares with Chromium.
- `HtmlSerializer` writes one extra `\n` after `<pre>`/`<textarea>`/`<listing>` when the content starts with a newline, because the parser drops one there; without it serialize→reparse loses a line each round.
- The self-closing flag is decided by `HtmlUtils.IsSelfClosingStartTag`, not `EndsWith("/>")`: in `<a href=x/>` the slash belongs to the unquoted value.
- `HtmlSerializer` entity-escapes text and attribute values; text under `script`/`style`/`xmp`/`iframe`/`noembed`/`noframes`/`plaintext`/`noscript` is written verbatim. Comment/Doctype nodes hold only their data/name (not the `<!--`/`<!DOCTYPE` delimiters).
- `EncodingDetector` resolves non-UTF labels through `CodePagesEncodingProvider` (part of the shared framework, no package needed). Per WHATWG, `iso-8859-1`/`latin1`/`ascii` labels mean windows-1252.

- Hot paths (`HtmlTokenizer`, `ArenaAllocator`, `StringInterner`) are `ref struct`/span-based (unsafe only where it pays) for near-zero allocation — preserve this discipline when touching them; don't introduce managed allocations or LINQ in per-character/per-node loops.
- "In table" is an insertion mode, not a property of the current node: `IsInTableInsertionMode()` looks for the nearest HTML table/section/row versus cell/caption on the stack, because foster-parented elements (`<table><p>`) sit on top of the stack while the parser is still in table mode. `PrepareTableStart` clears foster-parented content and closes an open `<caption>` before inserting table structure. Formatting markers are pushed and cleared only for HTML-namespace `td`/`th`/`caption`/`object`/`marquee`/`applet`/`template` — a MathML `<th>` must not clear one.
- `_openElements`/`_activeFormattingElements` handling in `HtmlParser` mirrors the WHATWG HTML5 tree construction + adoption agency algorithm (scope markers for `td`/`th`/`caption`/`object` are not implemented, so formatting elements can leak across table cells) — changes here are easy to get subtly wrong for misnested tags; check `AdoptionAgencyTests.cs`, `AdoptionAgencySpecTests.cs` and `MalformedHtmlTests.cs` after edits.
- In `CssSelectorParser`'s top-level compound-boundary scanner, `(...)` depth (for `:pseudo(...)` arguments) must stay tracked alongside `[...]` depth — a literal `+`/`~`/`>` inside a pseudo-class argument (e.g. `:nth-child(2n+1)`) will otherwise get misread as a combinator. This was a real, previously-undetected bug; if you touch that scanner, add a selector containing `+`/`~` inside parens to `SelectorPseudoTests.cs` to guard it.
- Benchmarks in `NkkinParser.Benchmarks/Benchmarks/` are written so every competitor (AngleSharp, HtmlAgilityPack, NkkinParser) does equivalent work inside the timed `[Benchmark]` methods — parsing cost lives in `[GlobalSetup]` for selector benchmarks, and parse/serialize/traverse variants are paired 1:1 across libraries in `ParsingBenchmark.cs`. Keep that symmetry when adding benchmarks; an unequal-work comparison silently invalidates the numbers (this happened before: comma-separated selectors weren't parsed as a list at all, so the old selector benchmark measured NkkinParser matching almost nothing against AngleSharp doing the real query).
- Performance claims/benchmarks in `README.md` and `NkkinParser/README.md` reflect specific past runs, not CI-verified continuous numbers — regenerate via the benchmark commands above before trusting specific figures on your own hardware.
- `NkkinParser.EnhancedDemo/` (not in `NkkinParser.sln`, built/run directly via its own `.csproj`) has several files each defining their own `Main`, disambiguated by `<StartupObject>` in the csproj — check/update that property when adding or running a different demo entry point there.
