# Migrating from HtmlAgilityPack

This guide maps the HtmlAgilityPack (HAP) API to NkkinParser. Most code ports line by line: load a document, query it, read or edit nodes, write it back out. The two real changes are that **queries use CSS selectors instead of XPath**, and that **the tree is the one a browser builds**, which can differ from HAP's tree on messy markup.

- [Install](#install)
- [Loading documents](#loading-documents)
- [XPath to CSS selectors](#xpath-to-css-selectors)
- [Reading nodes](#reading-nodes)
- [Editing the tree](#editing-the-tree)
- [Writing HTML back out](#writing-html-back-out)
- [Behaviour differences to check](#behaviour-differences-to-check)

## Install

```bash
dotnet remove package HtmlAgilityPack
dotnet add package NkkinParser
```

```csharp
using NkkinParser;   // replaces: using HtmlAgilityPack;
```

NkkinParser targets .NET 10 and .NET 11 and has no dependencies. If you used Fizzler (`HtmlAgilityPack.CssSelectors`) for `QuerySelectorAll`, remove it too: selectors are built in and keep the same method names.

## Loading documents

| HtmlAgilityPack | NkkinParser |
|---|---|
| `var doc = new HtmlDocument(); doc.LoadHtml(html);` | `var document = HtmlParser.Parse(html);` |
| `doc.Load("page.html")` | `HtmlParser.Parse(File.ReadAllBytes("page.html"))` (detects the encoding from the BOM or `<meta charset>`) |
| `doc.Load(stream)` | `HtmlParser.Parse(stream)` |
| `new HtmlWeb().Load(url)` / `LoadFromWebAsync(url)` | `await HtmlLoader.LoadAsync(url)` (also sets `document.BaseUri` for resolving links) |
| `doc.DetectEncodingAndLoad(path)` | `HtmlParser.Parse(bytes)`; read `DetectedEncoding` from `new HtmlParser(bytes)` if you need it |
| `doc.OptionFixNestedTags`, `OptionAutoCloseOnEnd`, … | Not needed: misnested and unclosed tags are always repaired the way browsers repair them |
| `doc.ParseErrors` | No equivalent: the parser never fails, it repairs |
| `doc.DocumentNode` | `document` (the `Document` node) or `document.DocumentElement` (the `<html>` element) |

```csharp
// HtmlAgilityPack
var web = new HtmlWeb();
var doc = web.Load("https://example.com/");
var title = doc.DocumentNode.SelectSingleNode("//title")?.InnerText;

// NkkinParser
var document = await HtmlLoader.LoadAsync("https://example.com/");
var title = document.Title;
```

## XPath to CSS selectors

NkkinParser has no XPath. `SelectNodes` becomes `QuerySelectorAll` and `SelectSingleNode` becomes `QuerySelector`. Every pair in this table returns the same elements on the same document:

| XPath (`SelectNodes`) | CSS (`QuerySelectorAll`) |
|---|---|
| `//a` | `a` |
| `//a[@href]` | `a[href]` |
| `//div[@id='main']` | `#main` (or `div#main`) |
| `//div[@class='card wide']` (exact attribute value) | `div[class='card wide']` |
| `//div[contains(concat(' ', normalize-space(@class), ' '), ' card ')]` (has the class) | `div.card` |
| `//div[contains(@class, 'card')]` (substring, also matches `cardinal`) | `div[class*='card']` |
| `//a[starts-with(@href, 'https')]` | `a[href^='https']` |
| `//*[@data-id]` | `[data-id]` |
| `//input[not(@disabled)]` | `input:not([disabled])` |
| `//ul/li` | `ul > li` |
| `//ul//a` | `ul a` |
| `//li[1]` | `li:first-of-type` |
| `//li[last()]` | `li:last-of-type` |
| `//li[position() > 3]` | `li:nth-of-type(n+4)` |
| `//h2/following-sibling::p` | `h2 ~ p` |
| `//h2/following-sibling::*[1][self::p]` | `h2 + p` |
| `//div[a]` | `div:has(> a)` |
| `//div[.//img]` | `div:has(img)` |
| `//a[contains(text(), 'Next')]` | `a:contains("Next")` |
| `//td \| //th` | `td, th` |

What XPath returns that CSS does not:

| XPath | NkkinParser |
|---|---|
| `//a/@href` (attribute values) | `document.QuerySelectorAll("a[href]").Select(a => a.GetAttribute("href"))` |
| `//p/text()` (text nodes) | `p.TextContent`, or `p.ChildNodes.OfType<Text>()` |
| `..` and `ancestor::div` | `element.ParentElement`, `element.Closest("div")`, `element.Ancestors()` |
| `count(//li)` | `document.QuerySelectorAll("li").Length` |

```csharp
// HtmlAgilityPack
var nodes = doc.DocumentNode.SelectNodes("//div[contains(@class,'product')]//a[@href]");
if (nodes != null)
    foreach (var a in nodes)
        Console.WriteLine(a.GetAttributeValue("href", ""));

// NkkinParser: never null, an empty array when nothing matches
foreach (var a in document.QuerySelectorAll("div.product a[href]"))
    Console.WriteLine(a.GetAttribute("href"));
```

Queries are compiled once and cached, so calling `QuerySelectorAll` with the same selector in a loop is cheap. For many queries on one large document, build an index once and pass it in: `var index = new NkkinParser.Indexing.DocumentIndex(document); document.QuerySelectorAll(".price", index);`.

## Reading nodes

| HtmlAgilityPack (`HtmlNode`) | NkkinParser (`Element`, `Node`) |
|---|---|
| `node.Name` | `element.TagName` (lower case, as in HAP) |
| `node.Id` | `element.Id` |
| `node.InnerText` | `element.TextContent` (entities decoded), or `element.ToPlainText()` for readable text with line breaks |
| `node.InnerHtml` / `node.OuterHtml` | `element.InnerHtml` / `element.OuterHtml` |
| `node.GetAttributeValue("href", "")` | `element.GetAttribute("href") ?? ""` |
| `node.Attributes["href"]?.Value` | `element.GetAttribute("href")` (`null` when missing) |
| `node.Attributes.Contains("href")` | `element.HasAttribute("href")` |
| `foreach (var attr in node.Attributes)` | `foreach (var attr in element.Attributes)` (`attr.Name`, `attr.Value`) |
| `node.HasClass("x")` | `element.HasClass("x")` |
| `node.GetClasses()` | `element.ClassList` |
| `node.ChildNodes` | `element.ChildNodes` (all nodes) or `element.Children` (elements only) |
| `node.ParentNode` | `node.Parent`, or `element.ParentElement` |
| `node.FirstChild`, `LastChild`, `NextSibling`, `PreviousSibling` | Same names; `FirstElementChild`, `NextElementSibling`, … skip text nodes |
| `node.Descendants("a")` | `element.QuerySelectorAll("a")` |
| `node.Elements("li")` | `element.QuerySelectorAll(":scope > li")` |
| `node.Ancestors()` | `element.Ancestors()` |
| `node.NodeType == HtmlNodeType.Element` | `node is Element` (or `node.NodeType == NodeType.Element`) |
| `((HtmlTextNode)node).Text` | `((Text)node).Data` (decoded) |
| `doc.GetElementbyId("main")` | `document.QuerySelector("#main")` |
| `HtmlEntity.DeEntitize(text)` | Not needed: text and attribute values are already decoded. `HtmlEntityDecoder.Decode(text)` exists for strings from elsewhere. |

## Editing the tree

| HtmlAgilityPack | NkkinParser |
|---|---|
| `node.SetAttributeValue("data-x", "1")` | `element.SetAttribute("data-x", "1")` |
| `node.Attributes.Remove("style")` | `element.RemoveAttribute("style")` |
| `node.AddClass("x")` / `RemoveClass("x")` | `element.AddClass("x")` / `RemoveClass("x")` |
| `doc.CreateElement("p")` | `document.CreateElement("p")` |
| `doc.CreateTextNode("hi")` | `document.CreateTextNode("hi")` (pass plain text, not escaped HTML) |
| `HtmlNode.CreateNode("<p>hi</p>")` | `HtmlParser.ParseFragment("<p>hi</p>")[0]` |
| `parent.AppendChild(child)` | `parent.AppendChild(child)` |
| `parent.InsertBefore(newChild, refChild)` | `parent.InsertBefore(newChild, refChild)` |
| `parent.RemoveChild(child)` / `node.Remove()` | `parent.RemoveChild(child)` / `node.Remove()` |
| `parent.ReplaceChild(newChild, oldChild)` | `oldChild.ReplaceWith(newChild)` |
| `node.Clone()` | `node.CloneNode()` (deep, detached) |
| `node.InnerHtml = "<b>x</b>"` | `element.InnerHtml = "<b>x</b>"` (parsed in the element's context, so `row.InnerHtml = "<td>1</td>"` works) |
| `node.InnerHtml = HtmlDocument.HtmlEncode(text)` | `element.SetTextContent(text)` |

```csharp
// HtmlAgilityPack
foreach (var script in doc.DocumentNode.SelectNodes("//script") ?? Enumerable.Empty<HtmlNode>())
    script.Remove();
var note = doc.CreateElement("p");
note.InnerHtml = HtmlDocument.HtmlEncode("Cleaned & checked");
doc.DocumentNode.SelectSingleNode("//body").AppendChild(note);

// NkkinParser
foreach (var script in document.QuerySelectorAll("script"))
    script.Remove();
var note = document.CreateElement("p");
note.SetTextContent("Cleaned & checked");
document.Body!.AppendChild(note);
```

Editing methods validate their input: appending a node into its own subtree, or adding children to a text node, throws instead of corrupting the tree.

## Writing HTML back out

| HtmlAgilityPack | NkkinParser |
|---|---|
| `doc.DocumentNode.OuterHtml` | `HtmlSerializer.Serialize(document)` |
| `doc.Save("out.html")` | `File.WriteAllText("out.html", HtmlSerializer.Serialize(document))` |
| `node.OuterHtml` | `element.OuterHtml` |

The output is normalized HTML5: attribute values are quoted, text is escaped, void elements have no end tag, and `<html>`, `<head>` and `<body>` are always written.

## Behaviour differences to check

- **No null results.** `SelectNodes` returns `null` when nothing matches; `QuerySelectorAll` returns an empty `ImmutableArray<Element>`. Use `.Length`, not `.Count`. `QuerySelector` returns `null` like `SelectSingleNode`.
- **Text is decoded.** HAP's `InnerText` keeps entities (`Fish &amp; chips`); `TextContent` returns `Fish & chips`. Remove `HtmlEntity.DeEntitize` calls, or text with a literal `&` gets decoded twice.
- **The tree has `<html>`, `<head>` and `<body>`**, even when the markup omits them, so `//body` and `body > div` always find something. HAP keeps only the tags that are written.
- **Misnested markup is repaired like a browser.** `<b><i></b></i>`, unclosed `<p>` and `<li>`, and content inside `<table>` (moved in front of the table) land where Chrome and Firefox put them. If your XPath relied on HAP's tree for broken markup, check the result in the browser's DevTools: NkkinParser builds that tree.
- **Whitespace is collapsed.** Whitespace-only text between block elements is dropped and runs of spaces become one, except in `<pre>`, `<textarea>`, `<script>` and `<style>`. Code that counted `ChildNodes` (which in HAP includes whitespace text nodes) should use `Children`.
- **Duplicate attributes keep the first value** (`<a href=x href=y>` → `x`), as in browsers. HAP keeps the last one.
- **Comments and doctypes** hold only their text: `Comment.Data` is ` c ` for `<!-- c -->`, without the delimiters.
- **Invalid selectors return no matches** rather than throwing, and pseudo-classes the engine does not implement (`:hover`, `:focus`) match nothing. The list of supported selectors is in the [README](../README.md#supported-css-selectors).
- **Parsing is synchronous and in memory.** `HtmlLoader.LoadAsync` is the async entry point for URLs; for very large inputs without a DOM, see `NkkinPullParser` in the [README](../README.md#streaming).
