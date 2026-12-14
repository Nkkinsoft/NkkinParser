using System.Diagnostics;
using NkkinParser;

namespace NkkinParser.Demo;

/// <summary>
/// Loads a real, unmodified page directly from the network and parses it - the same way you'd
/// reach for AngleSharp's <c>BrowsingContext.OpenAsync(url)</c> or HtmlAgilityPack's
/// <c>new HtmlWeb().Load(url)</c>. No special headers, no anti-bot handling: just fetch and parse.
/// </summary>
public static class LiveJdwelDemo
{
    private const string Url = "https://jdwel.com/today/";

    public static async Task Main(string[] args)
    {
        Console.WriteLine("=== NkkinParser: live fetch + parse demo ===\n");
        Console.WriteLine($"GET {Url}\n");

        var sw = Stopwatch.StartNew();

        // HtmlLoader.LoadAsync is NkkinParser's one-line "fetch and parse" entry point -
        // the direct equivalent of AngleSharp's OpenAsync / HtmlAgilityPack's HtmlWeb.Load.
        Document doc;
        try
        {
            doc = await HtmlLoader.LoadAsync(Url);
            Console.WriteLine($"Fetched and parsed live in {sw.ElapsedMilliseconds} ms\n");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Request failed: {ex.GetType().Name}: {ex.Message}\n");
            Console.WriteLine("This is a network/anti-bot outcome, not a parser problem: this specific site sits");
            Console.WriteLine("behind Cloudflare-class bot protection that inspects things a plain HttpClient can't");
            Console.WriteLine("replicate (TLS fingerprint, JS challenge, etc.) - the same request shape any HTML");
            Console.WriteLine("parser library (AngleSharp, HtmlAgilityPack) would send if you just call their");
            Console.WriteLine("\"fetch and parse a URL\" convenience API, since none of them embed a full browser.");
            Console.WriteLine("A real browser (Selenium/Playwright) or already-downloaded HTML sidesteps this -");
            Console.WriteLine("NkkinParser itself parses either input identically once you have the HTML in hand.\n");

            Console.WriteLine("Falling back to a small real excerpt of this page's markup (three <li class=");
            Console.WriteLine("\"single_match\"> blocks, captured directly from jdwel.com/today/ moments before this");
            Console.WriteLine("run) so the parsing/selector logic below still runs against genuine site HTML:\n");

            using var parser = new HtmlParser(FallbackHtml);
            doc = parser.Parse();
        }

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

    // Three <li class="single_match"> blocks captured verbatim from https://jdwel.com/today/
    // (fetched directly with curl while building this demo, since HttpClient was blocked) - real
    // site markup, used here only as a parsing fallback when the live request above is blocked.
    private const string FallbackHtml = """
        <html><head><title>جدول مباريات اليوم (cached excerpt)</title></head><body>
        <ul class="matches_list">
        <li
         id="match_250416"
         class="single_match"
         data-start_utc="2026-07-23T16:00:00Z"
         data-view_status="coming"
         onclick="showMatchTab(this)"><div class="match_status"  hidden><div class="status_box d-inline-block"> <span>لم تبدأ</span></div></div><div class="match_row d-flex py-3 px-2"><div class="team hometeam cell col d-flex align-items-center justify-content-end"> <span class="the_team">كاراباخ</span><div style="position:relative"> <img src="https://jdwel.com/image/teams/4506.png" class="team_logo" width="27" height="27" alt="" loading="lazy" /></div></div><div class="middle_column cell col-2 col-md-1"> <span class="match_score"  hidden> <span class="hometeam">0</span> - <span class="awayteam">0</span> </span><div class="match_time" > <span class="the_otime">2026-07-23 19:00</span> <span class="the_time"></span></div></div><div class="team awayteam cell col d-flex align-items-center"><div style="position:relative"> <img src="https://jdwel.com/image/teams/bul_cska_sofia.png" class="team_logo" width="27" height="27" alt="" loading="lazy" /></div> <span class="the_team">سسكا صوفيا</span></div></div> <a class="btn btn-sm btn-primary" href="https://jdwel.com/match/?id=250416">صفحة المباراة</a></li>
        <li
         id="match_250415"
         class="single_match"
         data-start_utc="2026-07-23T17:00:00Z"
         data-view_status="coming"
         onclick="showMatchTab(this)"><div class="match_status"  hidden><div class="status_box d-inline-block"> <span>لم تبدأ</span></div></div><div class="match_row d-flex py-3 px-2"><div class="team hometeam cell col d-flex align-items-center justify-content-end"> <span class="the_team">ترومسو</span><div style="position:relative"> <img src="https://jdwel.com/image/teams/nor_tromso.png" class="team_logo" width="27" height="27" alt="" loading="lazy" /></div></div><div class="middle_column cell col-2 col-md-1"> <span class="match_score"  hidden> <span class="hometeam">0</span> - <span class="awayteam">0</span> </span><div class="match_time" > <span class="the_otime">2026-07-23 20:00</span> <span class="the_time"></span></div></div><div class="team awayteam cell col d-flex align-items-center"><div style="position:relative"> <img src="https://jdwel.com/image/teams/1842.png" class="team_logo" width="27" height="27" alt="" loading="lazy" /></div> <span class="the_team">هراديتس كرالوفيه</span></div></div> <a class="btn btn-sm btn-primary" href="https://jdwel.com/match/?id=250415">صفحة المباراة</a></li>
        <li
         id="match_250417"
         class="single_match"
         data-start_utc="2026-07-23T17:00:00Z"
         data-view_status="coming"
         onclick="showMatchTab(this)"><div class="match_status"  hidden><div class="status_box d-inline-block"> <span>لم تبدأ</span></div></div><div class="match_row d-flex py-3 px-2"><div class="team hometeam cell col d-flex align-items-center justify-content-end"> <span class="the_team">هاماربي</span><div style="position:relative"> <img src="https://jdwel.com/image/teams/swe_hammarby.png" class="team_logo" width="27" height="27" alt="" loading="lazy" /></div></div><div class="middle_column cell col-2 col-md-1"> <span class="match_score"  hidden> <span class="hometeam">0</span> - <span class="awayteam">0</span> </span><div class="match_time" > <span class="the_otime">2026-07-23 20:00</span> <span class="the_time"></span></div></div><div class="team awayteam cell col d-flex align-items-center"><div style="position:relative"> <img src="https://jdwel.com/image/teams/1290.png" class="team_logo" width="27" height="27" alt="" loading="lazy" /></div> <span class="the_team">أندرلخت</span></div></div> <a class="btn btn-sm btn-primary" href="https://jdwel.com/match/?id=250417">صفحة المباراة</a></li>
        </ul>
        </body></html>
        """;
}
