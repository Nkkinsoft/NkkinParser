using BenchmarkDotNet.Attributes;

namespace NkkinParser.Benchmarks.Benchmarks;

// Reading the corpus as a token stream, without building a DOM: every start tag, end tag, text,
// comment and doctype, plus every attribute name and value of every start tag. HtmlKit is the
// maintained streaming tokenizer by MimeKit's author (AngleSharp and HtmlAgilityPack have no public
// streaming API). Both read from an in-memory string; HtmlKit's API takes a TextReader.
[MemoryDiagnoser]
public class RealPageStreamingBenchmark
{
    private RealPageCorpus.Page[] _pages = null!;

    [GlobalSetup]
    public void Setup() => _pages = RealPageCorpus.Pages;

    [Benchmark(Baseline = true)]
    public int HtmlKit_Tokenize()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            var tokenizer = new HtmlKit.HtmlTokenizer(new StringReader(page.Html));
            while (tokenizer.ReadNextToken(out var token))
            {
                n++;
                if (token is HtmlKit.HtmlTagToken tag && !tag.IsEndTag)
                {
                    foreach (var attribute in tag.Attributes) n += attribute.Name.Length + (attribute.Value?.Length ?? 0);
                }
            }
        }
        return n;
    }

    [Benchmark]
    public int NkkinPullParser_Tokenize()
    {
        int n = 0;
        foreach (var page in _pages)
        {
            var reader = new NkkinParser.NkkinPullParser(page.Html);
            while (reader.Read())
            {
                n++;
                if (reader.CurrentType == NkkinParser.NodeType.Element)
                {
                    var attributes = reader.GetAttributes();
                    for (int i = 0; i < attributes.Count; i++) { var (name, value) = attributes.GetAt(i); n += name.Length + value.Length; }
                }
            }
        }
        return n;
    }
}
