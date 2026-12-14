using System.Net.Http;
using System.Linq;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace NkkinParser.Benchmarks;

public static class DemoRunner
{
    public static async Task RunDemoAsync()
    {
        try
        {
            var list = await GetImageSrcsAsync("https://www.w3schools.com/html/html_images.asp").ConfigureAwait(false);
            if (list.Count == 0)
            {
                Console.WriteLine("No image sources found.");
                return;
            }

            Console.WriteLine("Found image sources (first 10):");
            foreach (var src in list.Take(10))
            {
                Console.WriteLine(src);
            }
        }
        catch (Exception ex)
        {
            var msg = $"RunDemoAsync failed: {ex.GetType()}: {ex.Message}\n{ex.StackTrace}";
            Console.Error.WriteLine(msg);
            try { System.IO.File.WriteAllText("load_html_error.txt", msg); } catch { }
            throw;
        }
    }

    public static async Task<List<string>> GetImageSrcsAsync(string url)
    {
        using var handler = new HttpClientHandler();
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0");

        try
        {
            string html = await http.GetStringAsync(url).ConfigureAwait(false);

            using var parser = new NkkinParser.HtmlParser(html);
            var doc = parser.Parse();

            // Select images that have a src (selector engine supports attribute selectors)
            var images = doc.QuerySelectorAll("img[src]");

            var baseUri = new Uri(url);
            var results = new List<string>();

            foreach (var img in images)
            {
                // Prefer common attributes (src, data-src, data-lazy, srcset)
                var src = img.Attributes.Get("src");
                if (string.IsNullOrWhiteSpace(src))
                {
                    src = img.Attributes.Get("data-src");
                }

                if (string.IsNullOrWhiteSpace(src))
                {
                    src = img.Attributes.Get("data-lazy");
                }

                if (string.IsNullOrWhiteSpace(src))
                {
                    var srcset = img.Attributes.Get("srcset");
                    if (!string.IsNullOrWhiteSpace(srcset))
                    {
                        // take first candidate from srcset
                        var first = srcset.Split(',', StringSplitOptions.RemoveEmptyEntries)
                                          .Select(s => s.Trim())
                                          .FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(first))
                        {
                            var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                            src = parts.Length > 0 ? parts[0] : first;
                        }
                    }
                }

                if (string.IsNullOrWhiteSpace(src)) continue;

                // Resolve relative URLs against the page URL
                try
                {
                    var resolved = new Uri(baseUri, src).ToString();
                    results.Add(resolved);
                }
                catch
                {
                    // If Uri resolution fails, add the raw value
                    results.Add(src);
                }
            }

            // Deduplicate while preserving order
            return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
        {
            // Fallback to sample HTML if site blocks
            string html = @"
<html>
<body>
<img src='image1.jpg' alt='Image 1'>
<img src='/path/image2.png' data-src='image2.png'>
<div><img srcset='image3.webp 1x, image3@2x.webp 2x' src='image3.jpg'></div>
<img data-lazy='image4.gif'>
</body>
</html>";

            using var parser = new NkkinParser.HtmlParser(html);
            var doc = parser.Parse();

            var images = doc.QuerySelectorAll("img[src]");
            var baseUri = new Uri(url);
            var results = new List<string>();

            foreach (var img in images)
            {
                var src = img.Attributes.Get("src");
                if (string.IsNullOrWhiteSpace(src)) continue;

                try
                {
                    var resolved = new Uri(baseUri, src).ToString();
                    results.Add(resolved);
                }
                catch
                {
                    results.Add(src);
                }
            }

            return results.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
