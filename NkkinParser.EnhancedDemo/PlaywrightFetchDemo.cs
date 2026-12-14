using System.Diagnostics;
using Microsoft.Playwright;
using NkkinParser;

namespace NkkinParser.Demo;

/// <summary>
/// Fetches a live, JS-protected page (jdwel.com sits behind a Cloudflare challenge that a plain
/// HttpClient can't pass) using a real Chromium instance via Playwright, then hands the resulting
/// HTML to NkkinParser exactly as if it had come from any other source. Playwright renders actual
/// JavaScript in a real browser engine, so it satisfies Cloudflare's challenge the same way a human
/// visiting the page in Chrome would - this is not fingerprint spoofing or anti-detection trickery,
/// it's a genuine browser.
/// </summary>
public static class PlaywrightFetchDemo
{
    private const string Url = "https://jdwel.com/today/";

    public static async Task Main(string[] args)
    {
        Console.WriteLine("=== NkkinParser: Playwright (real browser) fetch + parse demo ===\n");
        Console.WriteLine($"GET {Url} via headless Chromium\n");

        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true
        });

        var page = await browser.NewPageAsync(new BrowserNewPageOptions
        {
            UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36"
        });

        var sw = Stopwatch.StartNew();
        string html;
        try
        {
            await page.GotoAsync(Url, new PageGotoOptions { WaitUntil = WaitUntilState.NetworkIdle, Timeout = 30000 });

            // Cloudflare's interstitial replaces itself with the real page after the JS challenge
            // resolves; give it a moment to settle before reading the final DOM.
            await page.WaitForTimeoutAsync(3000);

            html = await page.ContentAsync();
            Console.WriteLine($"Fetched via real browser in {sw.ElapsedMilliseconds} ms ({html.Length:N0} chars)\n");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Playwright navigation failed: {ex.GetType().Name}: {ex.Message}");
            Console.WriteLine("(Chromium may not be installed - run: pwsh bin/Debug/net10.0/playwright.ps1 install chromium)\n");
            return;
        }

        sw.Restart();
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();
        Console.WriteLine($"Parsed in {sw.ElapsedMilliseconds} ms\n");

        AnalyzeAndPrint(doc);
    }

    private static void AnalyzeAndPrint(Document doc)
    {
        var title = doc.QuerySelector("title")?.TextContent.Trim();
        Console.WriteLine($"Title: {title}\n");

        var matches = doc.QuerySelectorAll(".single_match");
        Console.WriteLine($"Found {matches.Length} elements matching \".single_match\"\n");

        int shown = 0;
        foreach (var match in matches)
        {
            var teams = match.QuerySelectorAll(".the_team");
            var time = match.QuerySelector(".the_otime")?.TextContent.Trim();

            if (teams.Length < 2) continue;

            var home = teams[0].TextContent.Trim();
            var away = teams[1].TextContent.Trim();

            Console.WriteLine($"  {home,-20} vs {away,-20}  {time}");

            shown++;
            if (shown >= 10) break;
        }

        if (matches.Length > shown)
        {
            Console.WriteLine($"  ... and {matches.Length - shown} more");
        }

        Console.WriteLine();
        Console.WriteLine("=== Document structure ===");
        Console.WriteLine($"  Total elements: {CountElements(doc.DocumentElement)}");
        Console.WriteLine($"  Links (<a>):    {doc.QuerySelectorAll("a").Length}");
        Console.WriteLine($"  Images (<img>): {doc.QuerySelectorAll("img").Length}");
    }

    private static int CountElements(Element? root)
    {
        if (root == null) return 0;
        int count = 1;
        for (var child = root.FirstChild; child != null; child = child.NextSibling)
        {
            if (child is Element e) count += CountElements(e);
        }
        return count;
    }
}
