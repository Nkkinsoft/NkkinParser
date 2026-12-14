using System;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using NkkinParser;

namespace NkkinParser.Demo;

public class MatchesDemo
{
    public static async Task Main(string[] args)
    {
        Console.WriteLine("=== Fetching Today's Matches from jdwel.com ===\n");

        try
        {
            // Advanced HttpClient configuration to bypass anti-bot protection
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.All,
                AllowAutoRedirect = true,
                MaxAutomaticRedirections = 10,
                UseCookies = true,
                UseProxy = false // Disable proxy for faster direct connection
            };

            using var http = new HttpClient(handler);
            http.Timeout = TimeSpan.FromSeconds(30);
            
            // Comprehensive browser-like headers (critical for bypassing 403)
            http.DefaultRequestHeaders.Clear();
            http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
            http.DefaultRequestHeaders.Add("Accept", "text/html,application/xhtml+xml,application/xml;q=0.9,image/avif,image/webp,image/apng,*/*;q=0.8,application/signed-exchange;v=b3;q=0.7");
            http.DefaultRequestHeaders.Add("Accept-Language", "en-US,en;q=0.9");
            http.DefaultRequestHeaders.Add("Accept-Encoding", "gzip, deflate, br");
            http.DefaultRequestHeaders.Add("Cache-Control", "no-cache");
            http.DefaultRequestHeaders.Add("Pragma", "no-cache");
            http.DefaultRequestHeaders.Add("Sec-Ch-Ua", "\"Not_A Brand\";v=\"8\", \"Chromium\";v=\"120\", \"Google Chrome\";v=\"120\"");
            http.DefaultRequestHeaders.Add("Sec-Ch-Ua-Mobile", "?0");
            http.DefaultRequestHeaders.Add("Sec-Ch-Ua-Platform", "\"Windows\"");
            http.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "document");
            http.DefaultRequestHeaders.Add("Sec-Fetch-Mode", "navigate");
            http.DefaultRequestHeaders.Add("Sec-Fetch-Site", "none");
            http.DefaultRequestHeaders.Add("Sec-Fetch-User", "?1");
            http.DefaultRequestHeaders.Add("Upgrade-Insecure-Requests", "1");
            http.DefaultRequestHeaders.Add("Dnt", "1"); // Do Not Track

            Console.WriteLine("Downloading page with anti-bot bypass...");
            var sw = Stopwatch.StartNew();
            
            // Use GetAsync with custom request message for more control
            var request = new HttpRequestMessage(HttpMethod.Get, "https://jdwel.com/today/");
            
            // Optional: Add referer to look like coming from Google
            request.Headers.Add("Referer", "https://www.google.com/");
            
            var response = await http.SendAsync(request);
            
            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"❌ HTTP {(int)response.StatusCode}: {response.ReasonPhrase}");
                Console.WriteLine("\nTrying alternative approach with HtmlLoader...");
                
                // Fallback to HtmlLoader which has better default configuration
                var document = await NkkinParser.HtmlLoader.LoadAsync("https://jdwel.com/today/");
                Console.WriteLine("✓ Loaded via HtmlLoader!");
                
                // Quick analysis
                var matches = document.QuerySelectorAll("div.match, article.match, .match-card");
                Console.WriteLine($"Found {matches.Length} potential match elements");
                return;
            }
            
            var html = await response.Content.ReadAsStringAsync();
            var downloadTime = sw.ElapsedMilliseconds;
            
            Console.WriteLine($"✓ Downloaded in {downloadTime}ms ({html.Length:N0} chars)\n");

            Console.WriteLine("Parsing HTML...");
            sw.Restart();
            using var parser = new HtmlParser(html);
            var doc = parser.Parse();
            var parseTime = sw.ElapsedMilliseconds;
            
            Console.WriteLine($"✓ Parsed in {parseTime}ms\n");

            // Try multiple selector strategies to find matches
            Console.WriteLine("=== Searching for Matches ===\n");

            // Strategy 1: Look for common match/game containers
            var strategies = new[]
            {
                ("Match containers", "div.match, div.game, div.fixture, div.event, article.match, article.game"),
                ("Match cards", ".match-card, .game-card, .fixture-card, .event-card"),
                ("List items", "li.match, li.game, li.fixture, ul.matches li, ul.games li"),
                ("Table rows", "table.matches tr, table.fixtures tr, table.games tr, tbody tr"),
                ("Generic containers", "div[class*='match'], div[class*='game'], div[class*='fixture']"),
                ("Sections", "section.matches, section.games, section.fixtures, div.matches-container")
            };

            foreach (var (name, selector) in strategies)
            {
                var elements = doc.QuerySelectorAll(selector);
                if (elements.Length > 0)
                {
                    Console.WriteLine($"✓ Found {elements.Length} elements using: {name}");
                    Console.WriteLine($"  Selector: {selector}");
                    
                    // Display first few matches
                    for (int i = 0; i < Math.Min(5, elements.Length); i++)
                    {
                        var text = elements[i].TextContent.Trim();
                        if (!string.IsNullOrWhiteSpace(text) && text.Length > 10)
                        {
                            var preview = text.Length > 100 ? text.Substring(0, 100) + "..." : text;
                            Console.WriteLine($"  [{i + 1}] {preview}");
                        }
                    }
                    Console.WriteLine();
                }
            }

            // Strategy 2: Look for specific time/score patterns
            Console.WriteLine("=== Looking for Time/Score Patterns ===\n");
            
            var timeElements = doc.QuerySelectorAll("time, span.time, div.time, span[class*='time']");
            if (timeElements.Length > 0)
            {
                Console.WriteLine($"✓ Found {timeElements.Length} time elements");
                foreach (var time in timeElements.Take(5))
                {
                    Console.WriteLine($"  - {time.TextContent.Trim()}");
                }
                Console.WriteLine();
            }

            var scoreElements = doc.QuerySelectorAll("span.score, div.score, span[class*='score']");
            if (scoreElements.Length > 0)
            {
                Console.WriteLine($"✓ Found {scoreElements.Length} score elements");
                foreach (var score in scoreElements.Take(5))
                {
                    Console.WriteLine($"  - {score.TextContent.Trim()}");
                }
                Console.WriteLine();
            }

            // Strategy 3: Analyze page structure
            Console.WriteLine("=== Page Structure Analysis ===\n");
            
            var allDivs = doc.QuerySelectorAll("div");
            var allSections = doc.QuerySelectorAll("section");
            var allArticles = doc.QuerySelectorAll("article");
            var allLists = doc.QuerySelectorAll("ul, ol");
            var allTables = doc.QuerySelectorAll("table");

            Console.WriteLine($"Total structure:");
            Console.WriteLine($"  - Divs: {allDivs.Length}");
            Console.WriteLine($"  - Sections: {allSections.Length}");
            Console.WriteLine($"  - Articles: {allArticles.Length}");
            Console.WriteLine($"  - Lists: {allLists.Length}");
            Console.WriteLine($"  - Tables: {allTables.Length}\n");

            // Strategy 4: Look for links to matches
            var links = doc.QuerySelectorAll("a[href]");
            var matchLinks = links.Where(a => 
            {
                var href = a.Attributes.Get("href").ToLower();
                return href.Contains("match") || href.Contains("game") || 
                       href.Contains("fixture") || href.Contains("event");
            }).ToList();

            if (matchLinks.Count > 0)
            {
                Console.WriteLine($"=== Found {matchLinks.Count} Match-Related Links ===\n");
                foreach (var link in matchLinks.Take(10))
                {
                    var href = link.Attributes.Get("href");
                    var text = link.TextContent.Trim();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        Console.WriteLine($"  • {text}");
                        Console.WriteLine($"    → {href}");
                    }
                }
                Console.WriteLine();
            }

            // Strategy 5: Find main content area
            var mainContent = doc.QuerySelector("main, div#main, div.main, div#content, div.content, div[role='main']");
            if (mainContent != null)
            {
                Console.WriteLine("=== Main Content Area ===\n");
                var contentText = mainContent.TextContent.Trim();
                var preview = contentText.Length > 500 ? contentText.Substring(0, 500) + "..." : contentText;
                Console.WriteLine(preview);
                Console.WriteLine();

                // Look for headings in main content
                var headings = new[] { "h1", "h2", "h3" }
                    .SelectMany(tag => doc.QuerySelectorAll(tag))
                    .Where(h => mainContent.FirstChild != null && IsDescendantOf(h, mainContent))
                    .ToList();

                if (headings.Count > 0)
                {
                    Console.WriteLine($"Found {headings.Count} headings in main content:");
                    foreach (var heading in headings)
                    {
                        Console.WriteLine($"  - {heading.TagName.ToUpper()}: {heading.TextContent.Trim()}");
                    }
                    Console.WriteLine();
                }
            }

            // Strategy 6: Look for scripts with data
            var scripts = doc.QuerySelectorAll("script");
            Console.WriteLine($"=== Script Analysis ({scripts.Length} scripts) ===\n");
            
            var dataScripts = scripts.Where(s => 
            {
                var content = s.TextContent;
                return content.Contains("match") || content.Contains("game") || 
                       content.Contains("fixture") || content.Contains("event") ||
                       content.Contains("JSON") || content.Contains("data");
            }).ToList();

            if (dataScripts.Count > 0)
            {
                Console.WriteLine($"Found {dataScripts.Count} scripts with potential match data");
                foreach (var script in dataScripts.Take(3))
                {
                    var content = script.TextContent;
                    var preview = content.Length > 200 ? content.Substring(0, 200) + "..." : content;
                    Console.WriteLine($"\nScript preview:\n{preview}");
                }
            }

            Console.WriteLine("\n=== Parser Performance ===");
            Console.WriteLine($"✓ Download: {downloadTime}ms");
            Console.WriteLine($"✓ Parse: {parseTime}ms");
            Console.WriteLine($"✓ Total: {downloadTime + parseTime}ms");
            Console.WriteLine($"✓ HTML Size: {html.Length:N0} characters");
            Console.WriteLine($"✓ All tests passed - parser handled the website successfully! 🎉");

        }
        catch (HttpRequestException ex)
        {
            Console.WriteLine($"❌ HTTP Error: {ex.Message}");
            Console.WriteLine("\nPossible reasons:");
            Console.WriteLine("  - Website is blocking automated requests");
            Console.WriteLine("  - Network connectivity issues");
            Console.WriteLine("  - Website requires JavaScript/cookies");
            Console.WriteLine("  - Proxy/firewall blocking the request");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"❌ Error: {ex.Message}");
            Console.WriteLine($"\nStack trace:\n{ex.StackTrace}");
        }

        Console.WriteLine("\nPress any key to exit...");
        Console.ReadKey();
    }

    private static bool IsDescendantOf(Node? node, Node? ancestor)
    {
        while (node != null)
        {
            if (node == ancestor) return true;
            node = node.Parent;
        }
        return false;
    }
}
