using System.Net;
using System.Text;
using NkkinParser.Extraction;
using NkkinParser.Indexing;
using NkkinParser.Markdown;
using NkkinParser.Sanitization;
using NkkinParser.Selectors;
using NkkinParser.XPath;
using Xunit;

namespace NkkinParser.Tests;

/// <summary>Regression and feature tests covering audit fixes, security hardening, and enhancements.</summary>
public class AuditEnhancementTests
{
    [Fact]
    public void EncodingDetector_MetaPastMidpoint_DoesNotThrow()
    {
        var html = "<html><head><title>A somewhat longer title pushing meta past the midpoint</title><meta charset=\"windows-1252\"></head>";
        var encoding = EncodingDetector.Detect(Encoding.ASCII.GetBytes(html));
        Assert.Equal(1252, encoding.CodePage);
    }

    [Fact]
    public void EncodingDetector_IgnoresCommentedOutMetaCharset()
    {
        var html = "<!-- <meta charset=\"windows-1252\"> --><meta charset=\"utf-8\"><p>ok</p>";
        var encoding = EncodingDetector.Detect(Encoding.ASCII.GetBytes(html));
        Assert.Equal(Encoding.UTF8.CodePage, encoding.CodePage);
    }

    [Fact]
    public void HtmlEntityDecoder_ContainsEntity_SafeOnLargeInputs()
    {
        var noAmp = new string('a', 1000);
        Assert.False(HtmlEntityDecoder.ContainsEntity(noAmp));
        Assert.True(HtmlEntityDecoder.ContainsEntity(noAmp + "&amp;"));
    }

    [Fact]
    public void HtmlTokenizer_AbruptCommentBangDoesNotClosePrematurely()
    {
        var doc1 = HtmlParser.Parse("<!--!><script>alert(1)</script>-->");
        Assert.Null(doc1.QuerySelector("script"));
        var doc2 = HtmlParser.Parse("<!---!><script>alert(1)</script>-->");
        Assert.Null(doc2.QuerySelector("script"));

        // Normal abrupt-closing empty comments still work.
        var doc3 = HtmlParser.Parse("<!--><p>ok</p>");
        Assert.Equal("ok", doc3.QuerySelector("p")?.TextContent);
        var doc4 = HtmlParser.Parse("---><p>ok</p>");
        Assert.Equal("ok", doc4.QuerySelector("p")?.TextContent);
    }

    [Fact]
    public void HtmlTokenizer_LeadingEqualsAttributeName_DoesNotSwallowFollowingMarkup()
    {
        var doc = HtmlParser.Parse("<div =\"><p>hello</p>\"></div>");
        var p = doc.QuerySelector("p");
        Assert.NotNull(p);
        Assert.Equal("hello", p!.TextContent);
    }

    [Fact]
    public void PullParser_DecodesRcdataTitleAndTextarea_KeepsScriptRaw()
    {
        var parser = new NkkinPullParser("<title>A &amp; B</title><textarea>1 &lt; 2</textarea><script>a &amp; b</script>");
        var texts = new List<string>();
        while (parser.Read())
        {
            if (parser.CurrentType == NodeType.Text) texts.Add(parser.GetDecodedText());
        }
        Assert.Equal(["A & B", "1 < 2", "a &amp; b"], texts);
    }

    [Fact]
    public void StringInterner_ExcessiveCapacity_ThrowsInsteadOfInfiniteLoop()
    {
        using var arena = new ArenaAllocator();
        Assert.Throws<ArgumentOutOfRangeException>(() => new StringInterner(arena, int.MaxValue));
    }

    [Fact]
    public void ArenaAllocator_AllocateManagedAfterDispose_Throws()
    {
        var arena = new ArenaAllocator();
        arena.Dispose();
        Assert.Throws<ObjectDisposedException>(() => arena.AllocateManaged<Element>());
    }

    [Fact]
    public void HtmlSerializer_ForeignElementWithHtmlVoidName_EmitsClosingTag()
    {
        var doc = HtmlParser.Parse("<svg><link>inner</link></svg>");
        var svg = doc.QuerySelector("svg")!;
        Assert.Equal("<svg><link>inner</link></svg>", svg.OuterHtml);
    }

    [Fact]
    public void HtmlSerializer_PreLeadingCarriageReturn_RoundTrips()
    {
        var doc = HtmlParser.Parse("<pre>\r\nhello</pre>");
        var pre = doc.QuerySelector("pre")!;
        pre.SetTextContent("\rhello");
        string html = pre.OuterHtml;
        var reparsed = HtmlParser.Parse(html).QuerySelector("pre")!;
        Assert.Equal("\rhello", reparsed.TextContent);
    }

    [Fact]
    public void PlainText_SkipsSvgStyleAndScript()
    {
        var doc = HtmlParser.Parse("<body><p>Hello</p><svg><style>.a{fill:red}</style><script>alert(1)</script><text>World</text></svg></body>");
        var text = doc.ToPlainText();
        Assert.Contains("Hello", text);
        Assert.DoesNotContain("fill:red", text);
        Assert.DoesNotContain("alert(1)", text);
    }

    [Fact]
    public void Dom_ClassListIsCaseSensitive_AndInsertAdjacentTextChecksParentElement()
    {
        var doc = HtmlParser.Parse("<!DOCTYPE html><html><body><div class='Foo foo BAR foo'></div></body></html>");
        var div = doc.QuerySelector("div")!;
        Assert.Equal(["Foo", "foo", "BAR"], div.ClassList);

        doc.DocumentElement!.InsertAdjacentText(AdjacentPosition.BeforeBegin, "should-not-insert");
        Assert.DoesNotContain(doc.ChildNodes, n => n is Text);
    }

    [Fact]
    public void InnerHtml_RespectsDocumentQuirksMode()
    {
        // Quirks mode: <table> does not close an open <p>.
        var quirksDoc = HtmlParser.Parse("<div id=q></div>");
        quirksDoc.GetElementById("q")!.InnerHtml = "<p>a<table><tr><td>b</td></tr></table>";
        Assert.NotNull(quirksDoc.QuerySelector("#q p table"));

        // Standards mode: <table> closes an open <p>.
        var stdDoc = HtmlParser.Parse("<!DOCTYPE html><div id=s></div>");
        stdDoc.GetElementById("s")!.InnerHtml = "<p>a<table><tr><td>b</td></tr></table>";
        Assert.Null(stdDoc.QuerySelector("#s p table"));
    }

    [Fact]
    public void Selectors_NthEdgeCases_InvalidFormula_LargeWhitespace_AndOverflow()
    {
        var doc = HtmlParser.Parse("<ul><li>1</li><li>2</li><li>3</li><li>4</li></ul>");

        // Invalid b must not silently match 2n+0.
        Assert.Empty(doc.QuerySelectorAll("li:nth-child(2n+abc)"));

        // Huge whitespace between '+' and '1' must not overflow stack.
        string hugeSpaces = new string(' ', 200_000);
        var odd = doc.QuerySelectorAll($"li:nth-child(2n +{hugeSpaces}1)");
        Assert.Equal(["1", "3"], odd.Select(e => e.TextContent));

        // int.MinValue % -1 must not throw OverflowException.
        Assert.Empty(doc.QuerySelectorAll("li:nth-child(-n-2147483647)"));
    }

    [Fact]
    public void Selectors_EmptySubstringOperators_EmptyNot_MultipleIds_AndQuotedEscapes()
    {
        var doc = HtmlParser.Parse("<div id='a' title='x\" > y'><span id='b'>hi</span></div>");

        Assert.Empty(doc.QuerySelectorAll("[title^='']"));
        Assert.Empty(doc.QuerySelectorAll("[title$='']"));
        Assert.Empty(doc.QuerySelectorAll("[title*='']"));
        Assert.Empty(doc.QuerySelectorAll("div:not()"));
        Assert.Empty(doc.QuerySelectorAll("#a#b"));
        Assert.Single(doc.QuerySelectorAll("#a#a"));
        Assert.Single(doc.QuerySelectorAll("[title=\"x\\\" > y\"]"));
    }

    [Fact]
    public void Selectors_DeepNesting_DoesNotStackOverflow()
    {
        var doc = HtmlParser.Parse("<div>ok</div>");
        string deep = string.Concat(Enumerable.Repeat(":is(", 200)) + "div" + new string(')', 200);
        Assert.Empty(doc.QuerySelectorAll(deep));
    }

    [Fact]
    public void Selectors_DisabledRangeInput_DoesNotMatchInRange()
    {
        var doc = HtmlParser.Parse("<input type=range disabled><input type=range id=ok>");
        var matches = doc.QuerySelectorAll(":in-range");
        Assert.Single(matches);
        Assert.Equal("ok", matches[0].Id);
    }

    [Fact]
    public void Selectors_CompiledSelectorOverloads_AndMultiBranchIndexedOrdering()
    {
        var doc = HtmlParser.Parse("<div><p id=p1 class='a b'>1</p><span id=s1 class='b'>2</span><p id=p2 class='a'>3</p></div>");
        var index = new DocumentIndex(doc);
        var compiled = new CompiledSelector("#p2, #p1");

        var all = doc.QuerySelectorAll(compiled, index);
        Assert.Equal(["p1", "p2"], all.Select(e => e.Id));
        Assert.Equal("p1", doc.QuerySelector(compiled, index)?.Id);
        Assert.True(all[0].Matches(compiled));
        Assert.Equal("p1", all[0].Closest(compiled)?.Id);
        Assert.Single(doc.Body!.QuerySelectorAll(new CompiledSelector(".a.b")));
    }

    [Fact]
    public void QueryValue_CaseInsensitiveAttributeMerge_AndShortCircuit()
    {
        var doc = HtmlParser.Parse("<a href='/first'>1</a><area HREF='/second'><a href='/third'>3</a>");
        Assert.Equal<string>(["/first", "/second", "/third"], doc.QueryValues("a::attr(href), area::attr(HREF)"));
        Assert.Equal("/first", doc.QueryValue("a::attr(href), area::attr(HREF)"));
        Assert.Equal("1", doc.QueryValue("a::text"));
    }

    [Fact]
    public void XPath_NormalizeSpace_ProcessingInstruction_TemplateUnion_AndDepthGuard()
    {
        var doc = HtmlParser.Parse("<html><body><?php echo 1 ?><?other data ?><pre>a\tb\nc</pre><p>out</p><template><p>inside</p></template></body></html>");

        Assert.Equal("a b c", doc.EvaluateXPath("normalize-space(//pre)").AsString());
        Assert.Equal(2, doc.SelectNodes("//processing-instruction()").Length);
        var phpNodes = doc.SelectNodes("//processing-instruction('php')");
        Assert.Single(phpNodes);
        Assert.Equal("echo 1 ", doc.EvaluateXPath("string(//processing-instruction('php'))").AsString());
        Assert.Equal("php", doc.EvaluateXPath("local-name(//processing-instruction('php'))").AsString());

        // Union including template context must include descendants inside the template.
        var paragraphs = doc.SelectElements("(/ | //template)//p");
        Assert.Equal(["out", "inside"], paragraphs.Select(e => e.TextContent));

        // Relational comparison between node-sets.
        var nums = HtmlParser.Parse("<ul><li class=a>10</li><li class=a>20</li><li class=b>5</li><li class=b>15</li></ul>");
        Assert.True(nums.EvaluateXPath("//li[@class='a'] < //li[@class='b']").AsBoolean());
        Assert.True(nums.EvaluateXPath("//li[@class='a'] > //li[@class='b']").AsBoolean());
        Assert.False(nums.EvaluateXPath("//li[@class='b'] > //li[@class='a'][2]").AsBoolean());

        // Deeply nested parentheses throw XPathException instead of StackOverflowException.
        string deep = new string('(', 200) + "1" + new string(')', 200);
        Assert.Throws<XPathException>(() => XPathExpression.Compile(deep));
    }

    [Fact]
    public void Sanitizer_SrcsetDataImages_CalcNestedParens_FontName_DataAria_AndBackslashUrl()
    {
        var sanitizer = new HtmlSanitizer
        {
            AllowDataImages = true,
            AllowDataAttributes = true,
            AllowAriaAttributes = true
        };

        string img = "<img srcset=\"data:image/png;base64,iVBORw0KGgo= 1x, https://cdn.example/w_300,c_scale/a.png 2x\">";
        string cleanImg = sanitizer.Sanitize(img);
        Assert.Contains("data:image/png;base64,iVBORw0KGgo= 1x", cleanImg);
        Assert.Contains("https://cdn.example/w_300,c_scale/a.png 2x", cleanImg);

        string css = "<div style=\"width: calc((100% - 20px) / 2); font-family: 'Curlz MT';\" data-id=\"42\" aria-label=\"card\">ok</div>";
        string cleanCss = sanitizer.Sanitize(css);
        Assert.Contains("calc((100% - 20px) / 2)", cleanCss);
        Assert.Contains("Curlz MT", cleanCss);
        Assert.Contains("data-id=\"42\"", cleanCss);
        Assert.Contains("aria-label=\"card\"", cleanCss);

        // Dangerous url() / image() / backslash protocol-relative URLs remain blocked.
        string unsafeHtml = "<a href=\"\\\\evil.example/x\" target=\"\">x</a><div style=\"background-color: url(evil.png)\">y</div>";
        string cleanUnsafe = sanitizer.Sanitize(unsafeHtml);
        Assert.DoesNotContain("evil.example", cleanUnsafe);
        Assert.DoesNotContain("noopener", cleanUnsafe); // empty target="" does not open new window
        Assert.DoesNotContain("url(", cleanUnsafe);
    }

    [Fact]
    public void Extraction_TableRowspanZero_FormSubmitterAndLastSelected_MetadataCharset()
    {
        // Large table with rowspan="0" completes fast in O(R*C).
        var sb = new StringBuilder("<table><tr><td rowspan=0 colspan=5>span</td><td>a</td></tr>");
        for (int i = 0; i < 500; i++) sb.Append("<tr><td>r").Append(i).Append("</td></tr>");
        sb.Append("</table>");
        var table = HtmlParser.Parse(sb.ToString()).ExtractTables()[0];
        Assert.Equal(501, table.Rows.Count);
        Assert.Equal("span", table.Rows[500][0]);
        Assert.Equal("r499", table.Rows[500][5]);

        // Form: non-submit buttons are not submitted; single-choice select picks last selected option; detached form resolves absolute action.
        var formDoc = HtmlParser.Parse("""
            <form action="https://example.test/submit">
              <select name=choice><option value=a selected>A</option><option value=b selected>B</option></select>
              <button type=button name=btn value=no>No</button>
              <button type=submit name=go value=yes>Go</button>
            </form>
            """);
        var formEl = formDoc.QuerySelector("form")!;
        formEl.Remove(); // detach
        var form = formEl.ReadForm();
        Assert.Equal(new Uri("https://example.test/submit"), form.Action);
        Assert.Equal([new KeyValuePair<string, string>("choice", "b")], form.GetSubmission(submitter: "btn"));
        Assert.Equal(
            [new KeyValuePair<string, string>("choice", "b"), new KeyValuePair<string, string>("go", "yes")],
            form.GetSubmission(submitter: "go"));

        // PageMetadata http-equiv content-type with trailing parameter.
        var metaDoc = HtmlParser.Parse("<head><meta http-equiv='Content-Type' content='text/html; charset=utf-8; foo=bar'></head>");
        Assert.Equal("utf-8", metaDoc.ExtractMetadata().Charset);

        // ExtractImages with comma-containing CDN URL in srcset.
        var imgDoc = HtmlParser.Parse("<img srcset='https://cdn.test/w_300,c_scale/a.jpg 1x, https://cdn.test/w_600,c_scale/a.jpg 2x'>");
        var imgInfo = imgDoc.ExtractImages()[0];
        Assert.Equal(2, imgInfo.Candidates.Count);
        Assert.Equal("https://cdn.test/w_300,c_scale/a.jpg", imgInfo.Candidates[0].Url.AbsoluteUri);
    }

    [Fact]
    public void Markdown_NestedAnchorInsideCardLink_DoesNotCorruptState()
    {
        var doc = HtmlParser.Parse("<body><a href='https://a.test'><h1>Title</h1><p>Body</p></a><p>After</p></body>");
        var outer = doc.QuerySelector("a")!;
        var inner = doc.CreateElement("a");
        inner.SetAttribute("href", "https://b.test");
        var h2 = doc.CreateElement("h2");
        h2.SetTextContent("Inner");
        inner.AppendChild(h2);
        outer.AppendChild(inner);

        string md = doc.ToMarkdown();
        Assert.Contains("Title", md);
        Assert.Contains("After", md);
    }

    [Fact]
    public void StreamQuery_PreservesHeadAttributes_RejectsDirDefault_AndSupportsByteSpan()
    {
        var head = HtmlStreamQuery.QuerySelector("<head data-x='1'></head><body></body>", "head[data-x='1']");
        Assert.NotNull(head);
        Assert.Equal("1", head!.GetAttribute("data-x"));

        Assert.Throws<NotSupportedException>(() => HtmlStreamQuery.QuerySelectorAll("<div dir=rtl>x</div>", ":dir(rtl)"));
        Assert.Throws<NotSupportedException>(() => HtmlStreamQuery.QuerySelectorAll("<form><button>Go</button></form>", ":default"));

        Assert.Equal("/a", HtmlStreamQuery.QueryValue("<a href='/a'>1</a><a href='/b'>2</a>", "a::attr(href)"));
        Assert.Equal("1", HtmlStreamQuery.QueryValue("<a href='/a'>1</a><a href='/b'>2</a>", "a::text"));

        byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes("<p class=hi>café</p>")).ToArray();
        Assert.Equal("café", HtmlStreamQuery.QueryValue(bytes, "p.hi::text"));
    }

    [Fact]
    public async Task HtmlLoader_DoesNotFalsePositiveCloudflareOnPlain403()
    {
        using var client = new HttpClient(new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("<html><body>Access denied by app</body></html>")
            };
            response.Headers.TryAddWithoutValidation("cf-ray", "abc123");
            return response;
        }));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            HtmlLoader.LoadAsync(new Uri("https://example.test"), null, client));
        Assert.IsNotType<CloudflareChallengeException>(ex);
    }

    [Fact]
    public async Task HtmlLoader_DoesNotFalsePositiveCloudflareOn200OkContainingJustAMoment()
    {
        using var client = new HttpClient(new StubHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("<html><body><p>Just a moment... welcome to our story!</p></body></html>")
            };
            response.Headers.TryAddWithoutValidation("cf-ray", "abc123");
            return response;
        }));

        var doc = await HtmlLoader.LoadAsync(new Uri("https://example.test"), null, client);
        Assert.Contains("Just a moment...", doc.ToPlainText());
    }

    [Fact]
    public void EncodingDetector_HandlesStrayQuoteInMetaAndMalformedContentCharset()
    {
        byte[] strayQuote = Encoding.ASCII.GetBytes("<meta name=o'reilly><meta charset=windows-1251>");
        Assert.Equal("windows-1251", EncodingDetector.Detect(strayQuote).WebName);

        byte[] noSemicolon = Encoding.ASCII.GetBytes("<meta http-equiv=\"Content-Type\" content=\"text/html charset=windows-1252 foo\">");
        Assert.Equal("windows-1252", EncodingDetector.Detect(noSemicolon).WebName);
    }

    [Fact]
    public void HtmlSanitizer_RejectsMixedSlashProtocolRelativeUrls()
    {
        string clean = HtmlSanitizer.SanitizeHtml("<a href='/\\evil.com'>a</a><a href='\\/evil.com'>b</a><a href='\\\\evil.com'>c</a>");
        Assert.DoesNotContain("evil.com", clean);
    }

    [Fact]
    public void SelectedContent_DisplaySizeZeroAndOverflow()
    {
        var docZero = HtmlParser.Parse("<!DOCTYPE html><select size='0'><selectedcontent></selectedcontent><option>One</option></select>");
        Assert.Equal("One", docZero.QuerySelector("selectedcontent")!.TextContent);

        var docPlusTwo = HtmlParser.Parse("<!DOCTYPE html><select size='+2'><selectedcontent></selectedcontent><option>One</option></select>");
        Assert.Equal("", docPlusTwo.QuerySelector("selectedcontent")!.TextContent);

        var docOverflow = HtmlParser.Parse("<!DOCTYPE html><select size='999999999999'><selectedcontent></selectedcontent><option>One</option></select>");
        Assert.Equal("", docOverflow.QuerySelector("selectedcontent")!.TextContent);
    }

    [Fact]
    public void Selectors_Level4EdgeCases_ForgivingIs_StrictHas_NthOfDelimiter_PseudoArgs()
    {
        var doc = HtmlParser.Parse("<!DOCTYPE html><div><p class='item' id='p1'>1</p><p class='item' id='p2'>2</p><p class='item' id='p3'>3</p></div>");

        // :nth-child(An+B of.item) without space after "of"
        Assert.Equal(["p1", "p3"], doc.QuerySelectorAll("p:nth-child(odd of.item)").Select(e => e.Id).ToArray());

        // :is() / :where() are forgiving; :has() is unforgiving
        Assert.Single(doc.QuerySelectorAll(":is(#p1, ???)"));
        Assert.Single(doc.QuerySelectorAll(":where(#p2, ???)"));
        Assert.Empty(doc.QuerySelectorAll("div:has(#p1, )"));
        Assert.Empty(doc.QuerySelectorAll("div:has(#p1, ???)"));

        // Strict :dir / :heading / :lang argument validation
        Assert.Empty(doc.QuerySelectorAll(":dir(\"ltr\")"));
        Assert.Empty(doc.QuerySelectorAll(":heading(1, )"));
        Assert.Empty(doc.QuerySelectorAll(":lang(en, \"\")"));
    }

    [Fact]
    public void Selectors_DirBdiAndAutoSkipsScriptAndNestedDir()
    {
        var doc = HtmlParser.Parse("<!DOCTYPE html><div dir='rtl'><bdi id='b' dir=''>Hello</bdi></div><div id='d' dir='auto'><script>var x=1;</script><span dir='ltr'>Hi</span>مرحبا</div>");
        Assert.True(doc.GetElementById("b")!.Matches(":dir(ltr)"));
        Assert.True(doc.GetElementById("d")!.Matches(":dir(rtl)"));
    }

    [Fact]
    public void Selectors_FormStateDefaultAndRangeEdgeCases()
    {
        var doc = HtmlParser.Parse("""
            <!DOCTYPE html>
            <div id='f'></div>
            <form id='f'><button id='b1' form=''>NoOwner</button><button id='b2'>Real</button></form>
            <input id='badMin' type='number' min='abc' value='5'>
            <input id='badDate' type='date' min='2020-01-01' max='2020-12-31' value='invalid'>
            <input id='t1' type='time' min='09:00:00' max='10:00:00' value='09:00'>
            <input id='dt1' type='datetime-local' min='2024-01-01T00:00' max='2024-01-02T00:00' value='2024-01-01 12:00'>
            """);

        Assert.False(doc.GetElementById("b1")!.Matches(":default"));
        Assert.True(doc.GetElementById("b2")!.Matches(":default"));

        Assert.False(doc.GetElementById("badMin")!.Matches(":in-range"));
        Assert.False(doc.GetElementById("badMin")!.Matches(":out-of-range"));

        Assert.True(doc.GetElementById("badDate")!.Matches(":in-range"));
        Assert.True(doc.GetElementById("t1")!.Matches(":in-range"));
        Assert.True(doc.GetElementById("dt1")!.Matches(":in-range"));
    }

    [Fact]
    public void XPath_SpecEdgeCases_Round_TinyNumber_Unicode_Variables_Id()
    {
        var doc = HtmlParser.Parse("<!DOCTYPE html><p id='a'>😀b</p><p id='c'>ok</p>");

        // round() IEEE 754 precision
        Assert.Equal(0.0, doc.EvaluateXPath("round(0.49999999999999994)").AsNumber());
        Assert.Equal(4503599627370497.0, doc.EvaluateXPath("round(4503599627370497)").AsNumber());

        // Tiny double NumberToString never underflows to "0"
        string tiny = NkkinParser.XPath.XPathExpression.Compile("string($n)").Evaluate(doc, new Dictionary<string, object?> { ["n"] = 1e-29 }).AsString();
        Assert.NotEqual("0", tiny);
        Assert.StartsWith("0.000000", tiny);
        Assert.EndsWith("1", tiny);

        // Unicode scalar value string-length / substring / translate
        Assert.Equal(2.0, doc.EvaluateXPath("string-length(//p[@id='a'])").AsNumber());
        Assert.Equal("😀", doc.EvaluateXPath("substring(//p[@id='a'], 1, 1)").AsString());
        Assert.Equal("b", doc.EvaluateXPath("substring(//p[@id='a'], 2, 1)").AsString());
        Assert.Equal("Xb", doc.EvaluateXPath("translate(//p[@id='a'], '😀', 'X')").AsString());

        // DateTime and char variables don't throw InvalidCastException
        var vars = new Dictionary<string, object?> { ["ch"] = 'a', ["dt"] = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc) };
        Assert.Equal("a", NkkinParser.XPath.XPathExpression.Compile("$ch").Evaluate(doc, vars).AsString());
        Assert.StartsWith("2026-01-02", NkkinParser.XPath.XPathExpression.Compile("$dt").Evaluate(doc, vars).AsString());

        // id() lookup
        var byId = doc.SelectElements("id('c a')");
        Assert.Equal(["a", "c"], byId.Select(e => e.Id).ToArray());
    }

    [Fact]
    public void Extraction_MetadataFallbacks_ArticleImportant_FormDisabledSelect_SrcsetOnly()
    {
        var doc = HtmlParser.Parse("""
            <!DOCTYPE html>
            <html><head>
              <meta http-equiv="content-type" content="text/html; charset = utf-8">
              <meta property="og:image" content="">
              <meta name="twitter:image" content="https://cdn.test/img.png">
              <meta property="article:published_time" content="not-a-date">
              <meta name="date" content="2026-05-01">
            </head><body>
              <article><p>Visible main paragraph with plenty of words for extraction to keep cleanly.</p><div style="display: none !important">Hidden banner</div></article>
              <form><select name="s"><option value="a">A</option><option value="b" selected disabled>B</option></select></form>
              <img srcset="/rel.png 1x">
            </body></html>
            """);
        doc.BaseUri = new Uri("https://site.test/page");

        var meta = doc.ExtractMetadata();
        Assert.Equal("utf-8", meta.Charset);
        Assert.Equal(new Uri("https://cdn.test/img.png"), meta.Image);
        Assert.Equal(2026, meta.Published!.Value.Year);

        var article = doc.ExtractArticle();
        Assert.NotNull(article);
        Assert.DoesNotContain("Hidden banner", article!.Text);

        var form = doc.ExtractForms()[0];
        Assert.Empty(form.GetSubmission());

        var noBase = HtmlParser.Parse("<!DOCTYPE html><img srcset='/rel.png 1x'>");
        var imgs = noBase.ExtractImages();
        Assert.Single(imgs);
        Assert.Equal("/rel.png", imgs[0].Src);
    }

    [Fact]
    public void StreamQuery_FieldsetMultiLegendAndPlaintext()
    {
        string html = "<!DOCTYPE html><fieldset disabled><legend><input id='a'></legend><legend><input id='b'></legend></fieldset><plaintext><input id='c'>";
        var disabled = HtmlStreamQuery.QuerySelectorAll(html, "input:disabled");
        Assert.Single(disabled);
        Assert.Equal("b", disabled[0].Id);
        Assert.Null(HtmlStreamQuery.QuerySelector(html, "#c"));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> factory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(factory(request));
    }
}
