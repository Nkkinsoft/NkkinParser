// Chromium reference for the real-page benchmarks: how long the browser's own HTML parser takes on the
// same pages, and whether its selector counts agree with NkkinParser's.
//
// Usage:
//   dotnet build -c Release tools/BrowserBaseline
//   pwsh tools/BrowserBaseline/bin/Release/net10.0/playwright.ps1 install chromium   (once)
//   dotnet run -c Release --project tools/BrowserBaseline -- <folder-with-html-files> [runs]
//
// Chromium is timed inside the page with performance.now(), so the numbers leave out Playwright's
// process hop: DOMParser.parseFromString (scripts never run), then querySelectorAll or outerHTML.
// NkkinParser is timed in this process on the same decoded strings. This is a reference from a
// different category (a C++ engine with its own allocator and GC), not a like-for-like library race.
using System.Diagnostics;
using Microsoft.Playwright;
using NkkinParser;

if (args.Length == 0 || !Directory.Exists(args[0]))
{
    Console.Error.WriteLine("Usage: BrowserBaseline <folder-with-html-files> [runs]");
    return 2;
}
int runs = args.Length > 1 ? int.Parse(args[1]) : 15;

// The same selectors as NkkinParser.Benchmarks/RealPageCorpus.ScrapingSelectors.
string[] selectors =
{
    "title", "meta[name]", "link[rel='stylesheet']", "script[src]", "a[href]", "a[href^='http']", "img[src]",
    "h1, h2, h3", "p", "div p", "ul > li", "li:first-child", "table tr", "td", "[id]", "span[class]", "pre",
};

var files = Directory.GetFiles(args[0], "*.html").Order(StringComparer.Ordinal).ToArray();
var names = files.Select(Path.GetFileName).ToArray();
var pages = files.Select(f =>
{
    var bytes = File.ReadAllBytes(f);
    return EncodingDetector.Detect(bytes, null).GetString(bytes).TrimStart('﻿');
}).ToArray();
Console.WriteLine($"{pages.Length} pages, {pages.Sum(p => (long)p.Length) / 1024.0:N0} K characters, {runs} runs (median, min)");

using var playwright = await Playwright.CreateAsync();
await using var browser = await playwright.Chromium.LaunchAsync(new() { Headless = true });
var page = await browser.NewPageAsync();
Console.WriteLine($"Chromium {browser.Version}");
await page.EvaluateAsync("([pages, selectors]) => { window.__pages = pages; window.__selectors = selectors; }", new object[] { pages, selectors });

const string script = """
    ([mode, runs]) => {
      const pages = window.__pages, selectors = window.__selectors, parser = new DOMParser();
      const once = () => {
        let sink = 0;
        for (const html of pages) {
          const doc = parser.parseFromString(html, 'text/html');
          if (mode === 'query') for (const s of selectors) sink += doc.querySelectorAll(s).length;
          else if (mode === 'serialize') sink += doc.documentElement.outerHTML.length;
          else sink += doc.documentElement ? 1 : 0;
        }
        return sink;
      };
      for (let i = 0; i < 3; i++) once();
      const times = [];
      for (let i = 0; i < runs; i++) { const t = performance.now(); once(); times.push(performance.now() - t); }
      times.sort((a, b) => a - b);
      return [times[times.length >> 1], times[0]];
    }
    """;

double[] Nkkin(string mode)
{
    int Once()
    {
        int sink = 0;
        foreach (var html in pages)
        {
            using var parser = new HtmlParser(html);
            var doc = parser.Parse();
            if (mode == "query") foreach (var s in selectors) sink += doc.QuerySelectorAll(s).Length;
            else if (mode == "serialize") sink += doc.DocumentElement!.OuterHtml.Length;
            else sink += doc.DocumentElement != null ? 1 : 0;
        }
        return sink;
    }
    for (int i = 0; i < 3; i++) Once();
    var times = new List<double>();
    for (int i = 0; i < runs; i++) { var sw = Stopwatch.StartNew(); Once(); times.Add(sw.Elapsed.TotalMilliseconds); }
    times.Sort();
    return [times[times.Count / 2], times[0]];
}

Console.WriteLine();
Console.WriteLine($"{"",-16}{"Chromium (in page)",22}{"NkkinParser",22}");
foreach (var (label, mode) in new[] { ("Parse", "parse"), ("Parse + query", "query"), ("Parse + serialize", "serialize") })
{
    var chrome = await page.EvaluateAsync<double[]>(script, new object[] { mode, runs });
    var nkkin = Nkkin(mode);
    Console.WriteLine($"{label,-16}{$"{chrome[0]:F1} ms ({chrome[1]:F1})",22}{$"{nkkin[0]:F1} ms ({nkkin[1]:F1})",22}");
}

// Selector counts, page by page: a browser is the reference for what a parser should build.
Console.WriteLine();
var browserCounts = await page.EvaluateAsync<int[][]>("""
    () => window.__pages.map(html => {
      const doc = new DOMParser().parseFromString(html, 'text/html');
      return window.__selectors.map(s => doc.querySelectorAll(s).length);
    })
    """);
int differences = 0;
for (int p = 0; p < pages.Length; p++)
{
    using var parser = new HtmlParser(pages[p]);
    var doc = parser.Parse();
    for (int s = 0; s < selectors.Length; s++)
    {
        int ours = doc.QuerySelectorAll(selectors[s]).Length;
        if (ours == browserCounts[p][s]) continue;
        differences++;
        Console.WriteLine($"{names[p]}: {selectors[s]} Chromium {browserCounts[p][s]}, NkkinParser {ours}");
    }
}
Console.WriteLine(differences == 0
    ? $"Selector counts agree with Chromium on all {pages.Length} pages."
    : $"{differences} selector count(s) differ from Chromium.");
return 0;
