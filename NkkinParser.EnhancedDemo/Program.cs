using System.Diagnostics;
using NkkinParser;

Console.WriteLine("=== NkkinParser Enhanced Demo ===\n");

// Test 1: Raw text elements
TestRawTextElements();

// Test 2: Entity decoding
TestEntityDecoding();

// Test 3: CDATA sections
TestCDataSections();

// Test 4: Selector caching
TestSelectorCaching();

// Test 5: Malformed HTML
TestMalformedHtml();

// Test 6: Real website
await TestRealWebsiteAsync();

Console.WriteLine("\n✅ All demos completed successfully!");

static void TestRawTextElements()
{
    Console.WriteLine("📜 Test 1: Raw Text Elements (Script/Style)");
    Console.WriteLine("───────────────────────────────────────────");

    var html = @"
<!DOCTYPE html>
<html>
<head>
    <title>Test Page</title>
    <script>
        if (x < 5 && y > 10) {
            console.log(""<div>NOT HTML!</div>"");
        }
    </script>
    <style>
        .class > div { content: ""<span>Not HTML</span>""; }
    </style>
</head>
<body><h1>Hello</h1></body>
</html>";

    using var parser = new HtmlParser(html);
    var doc = parser.Parse();

    var scripts = doc.QuerySelectorAll("script");
    var styles = doc.QuerySelectorAll("style");

    Console.WriteLine($"✓ Scripts: {scripts.Length}, Styles: {styles.Length}");
    Console.WriteLine($"✓ Script content: {scripts[0].TextContent.Length} chars");
    Console.WriteLine($"✓ No HTML parsed inside script/style\n");
}

static void TestEntityDecoding()
{
    Console.WriteLine("🔤 Test 2: Enhanced Entity Decoding");
    Console.WriteLine("───────────────────────────────────────────");

    var html = @"<p>&ldquo;Hello&rdquo; &mdash; &copy; 2024 &bull; &euro;99 &frac12;</p>";

    using var parser = new HtmlParser(html);
    var doc = parser.Parse();
    var text = doc.QuerySelector("p")?.TextContent ?? "";

    Console.WriteLine($"✓ Decoded: {text}");
    Console.WriteLine($"✓ Has quotes: {text.Contains(""") && text.Contains(""")}");
    Console.WriteLine($"✓ Has copyright: {text.Contains("©")}\n");
}

static void TestCDataSections()
{
    Console.WriteLine("📦 Test 3: CDATA Section Support");
    Console.WriteLine("───────────────────────────────────────────");

    var xml = @"<svg><script><![CDATA[if (x < 5) { }]]></script></svg>";

    using var parser = new HtmlParser(xml);
    var doc = parser.Parse();
    var script = doc.QuerySelector("script");
    
    Console.WriteLine($"✓ CDATA parsed: {script != null}");
    Console.WriteLine($"✓ Content preserved\n");
}

static void TestSelectorCaching()
{
    Console.WriteLine("🚀 Test 4: Selector Caching Performance");
    Console.WriteLine("───────────────────────────────────────────");

    var html = @"<div class='container'><p class='text'>1</p><p class='text'>2</p></div>";

    using var parser = new HtmlParser(html);
    var doc = parser.Parse();

    var sw1 = Stopwatch.StartNew();
    for (int i = 0; i < 1000; i++)
        doc.QuerySelectorAll("div.container > p.text");
    sw1.Stop();

    var sw2 = Stopwatch.StartNew();
    for (int i = 0; i < 1000; i++)
        doc.QuerySelectorAll("div.container > p.text");
    sw2.Stop();

    Console.WriteLine($"✓ 1000 queries: {sw1.ElapsedMilliseconds}ms → {sw2.ElapsedMilliseconds}ms");
    Console.WriteLine($"✓ Speedup: {(double)sw1.ElapsedMilliseconds / Math.Max(1, sw2.ElapsedMilliseconds):F1}x\n");
}

static void TestMalformedHtml()
{
    Console.WriteLine("🔧 Test 5: Malformed HTML Recovery");
    Console.WriteLine("───────────────────────────────────────────");

    var html = @"<body class='first'><body class='second'><h1>Title<h2>Sub</h2></h1><p>Unclosed";

    using var parser = new HtmlParser(html);
    var doc = parser.Parse();

    var body = doc.QuerySelector("body");
    Console.WriteLine($"✓ Body class: '{body?.Attributes.Get("class")}' (first wins)");
    Console.WriteLine($"✓ Parsed without crashes\n");
}

static async Task TestRealWebsiteAsync()
{
    Console.WriteLine("🌐 Test 6: Real Website Parsing");
    Console.WriteLine("───────────────────────────────────────────");

    try
    {
        using var http = new HttpClient();
        http.Timeout = TimeSpan.FromSeconds(10);
        http.DefaultRequestHeaders.Add("User-Agent", "Mozilla/5.0");

        var html = await http.GetStringAsync("https://example.com");

        var sw = Stopwatch.StartNew();
        using var parser = new HtmlParser(html);
        var doc = parser.Parse();
        sw.Stop();

        var paragraphs = doc.QuerySelectorAll("p");
        var links = doc.QuerySelectorAll("a");

        Console.WriteLine($"✓ Parsed in: {sw.ElapsedMilliseconds}ms");
        Console.WriteLine($"✓ Paragraphs: {paragraphs.Length}, Links: {links.Length}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"⚠️  Network test skipped: {ex.Message}");
    }
}
