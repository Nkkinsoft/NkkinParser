using AngleSharp;
using AngleSharp.Html;
using BenchmarkDotNet.Attributes;
using HtmlAgilityPack;

namespace NkkinParser.Benchmarks.Benchmarks;

// Serializing an already-parsed document (parsing is in [GlobalSetup]): the default output, indented
// output and minified output, to a string and to a TextWriter. AngleSharp is compared with its
// PrettyMarkupFormatter and MinifyMarkupFormatter; HtmlAgilityPack has only the plain output, and only
// WriteTo is compared (its OuterHtml returns the markup it kept from the parse without serializing). The
// TextWriter methods write to TextWriter.Null so they measure the serializer, not the sink.
[MemoryDiagnoser]
public class SerializerBenchmark
{
    private NkkinParser.HtmlParser _parser = null!;
    private NkkinParser.Document _nkkinDoc = null!;
    private AngleSharp.Dom.IDocument _angleSharpDoc = null!;
    private HtmlDocument _hapDoc = null!;
    private readonly PrettyMarkupFormatter _pretty = new();
    private readonly MinifyMarkupFormatter _minify = new();

    [Params("Cards", "RealPages")]
    public string Input { get; set; } = "Cards";

    [GlobalSetup]
    public void Setup()
    {
        string html;
        if (Input == "RealPages")
        {
            // The corpus pages concatenated: one large, messy document.
            html = string.Concat(RealPageCorpus.Pages.Select(p => p.Html));
        }
        else
        {
            var sb = new System.Text.StringBuilder("<!DOCTYPE html><html><head><title>Cards</title></head><body><main>");
            for (int i = 0; i < 2000; i++)
                sb.Append($"<div class='card c{i % 5}' id='card-{i}'><!-- card {i} --><h2>Title {i}</h2><p>Some <b>bold</b> text &amp; a <a href='/item/{i}?a=1&b=2'>link</a>.</p><input type='checkbox' checked='' name='pick{i}'></div>");
            sb.Append("</main></body></html>");
            html = sb.ToString();
        }

        _parser = new NkkinParser.HtmlParser(html);
        _nkkinDoc = _parser.Parse();
        _angleSharpDoc = new AngleSharp.Html.Parser.HtmlParser().ParseDocument(html);
        _hapDoc = new HtmlDocument();
        _hapDoc.LoadHtml(html);
    }

    [GlobalCleanup]
    public void Cleanup() => _parser.Dispose();

    [Benchmark]
    public int AngleSharp_ToHtml() => _angleSharpDoc.ToHtml().Length;

    [Benchmark]
    public int NkkinParser_Serialize() => NkkinParser.HtmlSerializer.Serialize(_nkkinDoc).Length;

    [Benchmark]
    public int AngleSharp_Pretty() => _angleSharpDoc.ToHtml(_pretty).Length;

    [Benchmark]
    public int NkkinParser_Pretty() => NkkinParser.HtmlSerializer.Serialize(_nkkinDoc, NkkinParser.HtmlSerializerOptions.Pretty).Length;

    [Benchmark]
    public int AngleSharp_Minify() => _angleSharpDoc.ToHtml(_minify).Length;

    [Benchmark]
    public int NkkinParser_Minified() => NkkinParser.HtmlSerializer.Serialize(_nkkinDoc, NkkinParser.HtmlSerializerOptions.Minified).Length;

    [Benchmark]
    public void AngleSharp_ToTextWriter() => _angleSharpDoc.ToHtml(TextWriter.Null, HtmlMarkupFormatter.Instance);

    [Benchmark]
    public void HtmlAgilityPack_WriteTo() => _hapDoc.DocumentNode.WriteTo(TextWriter.Null);

    [Benchmark]
    public void NkkinParser_ToTextWriter() => NkkinParser.HtmlSerializer.Serialize(_nkkinDoc, TextWriter.Null);
}
