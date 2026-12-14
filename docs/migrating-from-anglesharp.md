# Migrating from AngleSharp

AngleSharp and NkkinParser both follow the WHATWG HTML standard and the DOM API, so most code ports by changing how the document is created and keeping the rest: `QuerySelector`, `QuerySelectorAll`, `TextContent`, `InnerHtml`, `GetAttribute`, `Closest`, `AppendChild` and friends have the same names. NkkinParser is a parser and selector engine, not a browsing engine: there are no typed element interfaces, no scripting and no CSS object model.

- [Install](#install)
- [Creating documents](#creating-documents)
- [Querying](#querying)
- [Elements and attributes](#elements-and-attributes)
- [Editing and serializing](#editing-and-serializing)
- [Behaviour differences to check](#behaviour-differences-to-check)

## Install

```bash
dotnet remove package AngleSharp
dotnet add package NkkinParser
```

```csharp
using NkkinParser;   // replaces: using AngleSharp; using AngleSharp.Dom; using AngleSharp.Html.Parser;
```

Both libraries have a class named `HtmlParser`, and both have a `NodeType` enum. While you migrate a project file by file with both packages installed, alias one of them:

```csharp
using AngleSharpParser = AngleSharp.Html.Parser.HtmlParser;
```

## Creating documents

| AngleSharp | NkkinParser |
|---|---|
| `new HtmlParser().ParseDocument(html)` | `HtmlParser.Parse(html)` |
| `await parser.ParseDocumentAsync(stream, cancellationToken)` | `HtmlParser.Parse(stream)`, or `await foreach (var node in HtmlParser.ParseAsync(stream, ct))` |
| `BrowsingContext.New(Configuration.Default.WithDefaultLoader()).OpenAsync(url)` | `await HtmlLoader.LoadAsync(url)` |
| `parser.ParseFragment(html, contextElement)` | `HtmlParser.ParseFragment(html, "tr")` (the context is a tag name) |
| `document.Url`, `document.BaseUrl` | `document.BaseUri` (set by `HtmlLoader`, or assign it yourself) |
| `document.Dispose()` | Nothing to dispose after `HtmlParser.Parse`. A parser created with `new HtmlParser(...)` is `IDisposable`. |

```csharp
// AngleSharp
var config = Configuration.Default.WithDefaultLoader();
var context = BrowsingContext.New(config);
var document = await context.OpenAsync("https://example.com/");

// NkkinParser
var document = await HtmlLoader.LoadAsync("https://example.com/");
```

`HtmlLoader` fetches one page (HTTP and HTTPS, compressed responses, a 32 MiB default size cap, the `Content-Type` charset). It does not load scripts, stylesheets or frames.

## Querying

| AngleSharp | NkkinParser |
|---|---|
| `document.QuerySelector("a")` | `document.QuerySelector("a")` |
| `document.QuerySelectorAll("a")` (`IHtmlCollection<IElement>`) | `document.QuerySelectorAll("a")` (`ImmutableArray<Element>`); `.Length` works on both |
| `document.GetElementById("main")` | `document.QuerySelector("#main")` |
| `document.GetElementsByClassName("card")` | `document.QuerySelectorAll(".card")` |
| `document.GetElementsByTagName("p")` | `document.QuerySelectorAll("p")` |
| `element.Descendants<IElement>()` | `element.Descendants()` |
| `element.Matches("li.active")` / `element.Closest("ul")` | `element.Matches("li.active")` / `element.Closest("ul")` |
| AngleSharp.XPath | No XPath; see the [XPath to CSS table](migrating-from-htmlagilitypack.md#xpath-to-css-selectors) |

NkkinParser supports the Selectors Level 4 essentials, including `:is()`, `:where()`, `:not()` with lists, `:has()` and `:nth-child(An+B of S)` ([full list](../README.md#supported-css-selectors)). For many queries on one large document, build an index once and pass it in:

```csharp
var index = new NkkinParser.Indexing.DocumentIndex(document);
var prices = document.QuerySelectorAll(".product .price", index);
```

## Elements and attributes

| AngleSharp (`IElement`) | NkkinParser (`Element`) |
|---|---|
| `element.TagName` (`"DIV"`) / `element.LocalName` (`"div"`) | `element.TagName` (`"div"`, lower case) |
| `element.Id`, `element.ClassName` | `element.Id`, `element.ClassName` |
| `element.ClassList.Contains("x")` | `element.HasClass("x")` |
| `element.ClassList.Add("x")` / `.Remove("x")` | `element.AddClass("x")` / `element.RemoveClass("x")` |
| `element.GetAttribute("href")` | `element.GetAttribute("href")` |
| `element.SetAttribute("data-x", "1")` / `RemoveAttribute` / `HasAttribute` | Same names |
| `element.TextContent` | `element.TextContent` (whitespace collapsed, see below) or `element.ToPlainText()` |
| `element.TextContent = "x"` | `element.SetTextContent("x")` |
| `element.InnerHtml` / `element.OuterHtml` | Same names; the `InnerHtml` setter parses in the element's context, as in AngleSharp |
| `element.Children`, `ChildNodes`, `ParentElement` | Same names |
| `FirstElementChild`, `NextElementSibling`, `PreviousElementSibling` | Same names |
| `element.Ancestors<IElement>()` | `element.Ancestors()` |
| `((IHtmlAnchorElement)a).Href` | `a.ResolveUrl()` (resolved against `document.BaseUri` and `<base href>`) |
| `((IHtmlImageElement)img).Source` | `img.ResolveUrl("src")` |
| `((IHtmlInputElement)input).Value` | `input.GetAttribute("value")` |
| `((IHtmlInputElement)input).IsChecked` | `input.HasAttribute("checked")`, or `input.Matches(":checked")` |
| `document.Title`, `Head`, `Body`, `DocumentElement` | Same names |

```csharp
// AngleSharp
foreach (var a in document.QuerySelectorAll("a[href]").OfType<IHtmlAnchorElement>())
    Console.WriteLine($"{a.TextContent.Trim()} -> {a.Href}");

// NkkinParser
foreach (var a in document.QuerySelectorAll("a[href]"))
    Console.WriteLine($"{a.TextContent} -> {a.ResolveUrl()}");
```

## Editing and serializing

| AngleSharp | NkkinParser |
|---|---|
| `document.CreateElement("p")`, `CreateTextNode("x")` | Same names |
| `parent.AppendChild(child)`, `InsertBefore(child, reference)`, `RemoveChild(child)` | Same names |
| `element.Remove()` | `element.Remove()` |
| `element.ReplaceWith(other)` | `element.ReplaceWith(other)` |
| `element.Clone(true)` | `element.CloneNode()` (deep by default) |
| `document.ToHtml()` / `element.ToHtml()` | `HtmlSerializer.Serialize(document)` / `element.OuterHtml` |
| `document.DocumentElement.OuterHtml` | `HtmlSerializer.Serialize(document)` (includes the doctype) |

```csharp
// AngleSharp
var row = document.QuerySelector("tr")!;
row.InnerHtml = "<td>1</td><td>2</td>";
var html = document.ToHtml();

// NkkinParser
var row = document.QuerySelector("tr")!;
row.InnerHtml = "<td>1</td><td>2</td>";
var html = HtmlSerializer.Serialize(document);
```

## Behaviour differences to check

- **`TagName` is lower case.** AngleSharp's `TagName` is `"DIV"` for HTML elements; NkkinParser's is `"div"`, like AngleSharp's `LocalName`. Comparisons such as `element.TagName == "DIV"` must change. SVG elements keep their camelCase (`foreignObject`).
- **Whitespace is collapsed.** AngleSharp keeps text exactly as written. NkkinParser drops whitespace-only text between block elements and collapses runs of spaces, keeping `<pre>`, `<textarea>`, `<script>` and `<style>` verbatim. A `<div>` holding two indented `<p>` has 5 child nodes in AngleSharp and 2 in NkkinParser, and `TextContent` has fewer spaces. The words are the same: the project checks body text against AngleSharp on 28 real pages with whitespace ignored.
- **No typed element interfaces.** There is no `IHtmlAnchorElement`, `IHtmlFormElement` or `IHtmlInputElement`; read attributes instead, and use `ResolveUrl()` for absolute links.
- **No live state.** No scripting (AngleSharp.Js), no CSS object model or computed styles (AngleSharp.Css), and no form submission. Form pseudo-classes such as `:checked` and `:disabled` read the markup.
- **Results are snapshots.** `GetElementsByClassName` in AngleSharp returns a live collection; `QuerySelectorAll` returns an immutable array that does not change when the tree does. A `DocumentIndex` built before an edit does not see the edit: build a new one.
- **Invalid selectors return no matches.** AngleSharp throws a `DomException` for a selector it cannot parse; NkkinParser returns an empty result (and `null` from `QuerySelector`). Validate selectors that come from users before relying on an empty result.
- **`<template>` content** is reachable from the template element (`template.QuerySelectorAll("li")`) rather than through a `Content` fragment.
- **Scripting is off.** The tree is the one a browser builds with scripting disabled, so `<noscript>` content is parsed as markup. In a `<frameset>` document, AngleSharp's `document.Body` returns the `frameset` element; NkkinParser's returns `null`, so query `frameset` instead. The [README](../README.md#limitations) lists the remaining limits.
