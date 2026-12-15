using System.Text;

namespace NkkinParser.Benchmarks;

/// <summary>
/// Loads the real-page corpus used by the RealPage* benchmarks: every *.html file in the folder named
/// by the NKKIN_CORPUS environment variable (fill it with tools/fetch-corpus.sh). Pages are third-party
/// content and are never committed. BenchmarkDotNet runs each benchmark in a child process, which
/// inherits the variable.
/// </summary>
public static class RealPageCorpus
{
    public const string EnvironmentVariable = "NKKIN_CORPUS";

    public sealed record Page(string Name, string Html, byte[] Bytes);

    private static Page[]? _pages;

    public static Page[] Pages => _pages ??= Load();

    public static string Describe()
    {
        var pages = Pages;
        long total = pages.Sum(p => (long)p.Bytes.Length);
        var sizes = pages.Select(p => p.Bytes.Length).OrderBy(s => s).ToArray();
        return $"{pages.Length} pages, {total / 1024.0:N0} KB in total " +
               $"(smallest {sizes[0] / 1024.0:N1} KB, median {sizes[sizes.Length / 2] / 1024.0:N1} KB, largest {sizes[^1] / 1024.0:N0} KB)";
    }

    private static Page[] Load()
    {
        string? dir = Environment.GetEnvironmentVariable(EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            throw new InvalidOperationException(
                $"Set {EnvironmentVariable} to a folder of real HTML pages, for example: " +
                $"tools/fetch-corpus.sh ~/nkkin-corpus && {EnvironmentVariable}=~/nkkin-corpus dotnet run -c Release " +
                "--project NkkinParser.Benchmarks -- --filter *RealPage*");
        }

        var pages = Directory.EnumerateFiles(dir, "*.html")
            .Order(StringComparer.Ordinal)
            .Select(path =>
            {
                var bytes = File.ReadAllBytes(path);
                // Decode the way a browser would (BOM / meta charset / UTF-8), so every library gets the same text.
                var html = NkkinParser.EncodingDetector.Detect(bytes, null).GetString(bytes).TrimStart('﻿');
                return new Page(Path.GetFileName(path), html, bytes);
            })
            .Where(p => p.Html.Length > 0)
            .ToArray();

        if (pages.Length == 0)
            throw new InvalidOperationException($"{EnvironmentVariable}={dir} contains no non-empty *.html files.");
        return pages;
    }

    /// <summary>Selectors a scraper typically runs on an arbitrary page; every library supports all of them.</summary>
    public static readonly string[] ScrapingSelectors =
    {
        "title",
        "meta[name]",
        "link[rel='stylesheet']",
        "script[src]",
        "a[href]",
        "a[href^='http']",
        "img[src]",
        "h1, h2, h3",
        "p",
        "div p",
        "ul > li",
        "li:first-child",
        "table tr",
        "td",
        "[id]",
        "span[class]",
        "pre",
    };
}
