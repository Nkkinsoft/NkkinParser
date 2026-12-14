using BenchmarkDotNet.Attributes;
using NkkinParser.Sanitization;

namespace NkkinParser.Benchmarks.Benchmarks;

// HTML string in, cleaned HTML string out, with each library's default settings. "Clean" is a
// typical user comment with formatting, links and an image; "Hostile" mixes it with script,
// event handlers, javascript: URLs, style tricks and unknown tags. The competitor is Ganss.Xss
// HtmlSanitizer, the usual .NET choice (built on AngleSharp).
[MemoryDiagnoser]
public class SanitizerBenchmark
{
    [Params("Clean", "Hostile")]
    public string Input { get; set; } = "";

    private string _html = "";
    private readonly Ganss.Xss.HtmlSanitizer _ganss = new();
    private readonly HtmlSanitizer _nkkin = new();

    [GlobalSetup]
    public void Setup()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 50; i++)
        {
            sb.Append($"<p>Comment {i} with <b>bold</b>, <i>italic</i> and <a href=\"https://example.test/{i}\" title=\"t\">a link</a>.</p>");
            sb.Append($"<ul><li>One</li><li>Two <code>x &lt; y</code></li></ul><img src=\"/img/{i}.png\" alt=\"pic\" width=\"20\">");
            if (Input == "Hostile")
            {
                sb.Append("<script>alert(1)</script><img src=x onerror=alert(1)><a href=\"java&#x09;script:alert(1)\">x</a>");
                sb.Append("<div style=\"color:red;background:url(javascript:alert(1))\">styled</div><custom-tag>kept</custom-tag>");
                sb.Append("<svg onload=alert(1)><circle/></svg><iframe src=\"https://evil.test\"></iframe>");
            }
        }
        _html = sb.ToString();
    }

    [Benchmark(Baseline = true)]
    public string Ganss_HtmlSanitizer() => _ganss.Sanitize(_html);

    [Benchmark]
    public string NkkinParser_HtmlSanitizer() => _nkkin.Sanitize(_html);
}
