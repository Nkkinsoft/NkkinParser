using NkkinParser;
using NkkinParser.Sanitization;
using Xunit;

namespace NkkinParser.Tests;

public class SanitizerTests
{
    // Vectors from the OWASP XSS filter evasion cheat sheet, html5sec.org and mutation-XSS reports,
    // plus the usual entity, whitespace and case tricks.
    public static TheoryData<string> XssVectors() => new()
    {
        "<script>alert(1)</script>",
        "<SCRIPT SRC=http://xss.test/xss.js></SCRIPT>",
        "<IMG SRC=\"javascript:alert('XSS');\">",
        "<IMG SRC=javascript:alert('XSS')>",
        "<IMG SRC=JaVaScRiPt:alert('XSS')>",
        "<IMG SRC=`javascript:alert(\"RSnake says, 'XSS'\")`>",
        "<a href=\"javascript:alert(1)\">x</a>",
        "<a href=\" javascript:alert(1)\">x</a>",
        "<a href=\"java\tscript:alert(1)\">x</a>",
        "<a href=\"java&#x09;script:alert(1)\">x</a>",
        "<a href=\"java&#10;script:alert(1)\">x</a>",
        "<a href=\"&#14;  javascript:alert(1)\">x</a>",
        "<a href=\"javascript&colon;alert(1)\">x</a>",
        "<a href=\"&#106;&#97;&#118;&#97;&#115;&#99;&#114;&#105;&#112;&#116;&#58;&#97;&#108;&#101;&#114;&#116;&#40;&#39;&#88;&#83;&#83;&#39;&#41;\">x</a>",
        "<a href=\"&#0000106&#0000097&#0000118&#0000097&#0000115&#0000099&#0000114&#0000105&#0000112&#0000116&#0000058&#0000097\">x</a>",
        "<a href=\"&#x6A&#x61&#x76&#x61&#x73&#x63&#x72&#x69&#x70&#x74&#x3A&#x61\">x</a>",
        "<a href=\"vbscript:msgbox(1)\">x</a>",
        "<a href=\"data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg==\">x</a>",
        "<img src=\"data:image/svg+xml;base64,PHN2Zz48L3N2Zz4=\">",
        "<img src=x onerror=alert(1)>",
        "<img src=x OnErRoR=alert(1)>",
        "<img/src=x/onerror=alert(1)>",
        "<img src=\"x\" onerror\n=\"alert(1)\">",
        "<body onload=alert(1)>",
        "<svg onload=alert(1)>",
        "<svg><script>alert(1)</script></svg>",
        "<svg><a xlink:href=\"javascript:alert(1)\"><text>x</text></a></svg>",
        "<math><mtext><table><mglyph><style><img src=x onerror=alert(1)></style></mglyph></table></mtext></math>",
        "<math><mi xlink:href=\"javascript:alert(1)\">x</mi></math>",
        "<iframe src=\"javascript:alert(1)\"></iframe>",
        "<iframe srcdoc=\"<script>alert(1)</script>\"></iframe>",
        "<object data=\"javascript:alert(1)\"></object>",
        "<embed src=\"javascript:alert(1)\">",
        "<form action=\"javascript:alert(1)\"><button>x</button></form>",
        "<button formaction=\"javascript:alert(1)\">x</button>",
        "<input onfocus=alert(1) autofocus>",
        "<details open ontoggle=alert(1)>",
        "<video><source onerror=alert(1)></video>",
        "<audio src=x onerror=alert(1)>",
        "<marquee onstart=alert(1)>x</marquee>",
        "<isindex action=javascript:alert(1) type=image>",
        "<META HTTP-EQUIV=\"refresh\" CONTENT=\"0;url=javascript:alert('XSS');\">",
        "<LINK REL=\"stylesheet\" HREF=\"javascript:alert('XSS');\">",
        "<BASE HREF=\"javascript:alert('XSS');//\">",
        "<STYLE>@import'http://xss.test/xss.css';</STYLE>",
        "<STYLE>BODY{-moz-binding:url(\"http://xss.test/xss.xml#xss\")}</STYLE>",
        "<DIV STYLE=\"background-image: url(javascript:alert('XSS'))\">x</DIV>",
        "<DIV STYLE=\"background-image:\\0075\\0072\\006C\\0028'\\006a\\0061\\0076\\0061\\0073\\0063\\0072\\0069\\0070\\0074\\003a\\0061\\006c\\0065\\0072\\0074\\0028.1027\\0058.1053\\0053\\0027\\0029'\\0029\">x</DIV>",
        "<DIV STYLE=\"width: expression(alert('XSS'));\">x</DIV>",
        "<div style=\"color: red; background: url(http://x.test/a.png)\">x</div>",
        "<div style=\"color: red; behavior: url(x.htc)\">x</div>",
        "<div style=\"color:/**/expression(alert(1))\">x</div>",
        "<p style=\"font-family: 'a';}</style><script>alert(1)</script>\">x</p>",
        "<TABLE BACKGROUND=\"javascript:alert('XSS')\"><tr><td>x</td></tr></TABLE>",
        "<TD BACKGROUND=\"javascript:alert('XSS')\">",
        "<a href=\"#\" onclick=\"alert(1)\">x</a>",
        "<a href=x onmouseover=alert(1)>x</a>",
        "<noscript><p title=\"</noscript><img src=x onerror=alert(1)>\"></noscript>",
        "<template><img src=x onerror=alert(1)></template>",
        "<xmp><img src=x onerror=alert(1)></xmp>",
        "<title><img src=x onerror=alert(1)></title>",
        "<textarea><img src=x onerror=alert(1)></textarea>",
        "<!--<img src=x onerror=alert(1)>-->",
        "<![CDATA[<img src=x onerror=alert(1)>]]>",
        "<img src=\"x\"\" onerror=\"alert(1)\">",
        "<img \"\"\"><SCRIPT>alert(\"XSS\")</SCRIPT>\">",
        "<<SCRIPT>alert(\"XSS\");//<</SCRIPT>",
        "<SCRIPT/XSS SRC=\"http://xss.test/xss.js\"></SCRIPT>",
        "<IMG SRC=\"jav&#x0D;ascript:alert('XSS');\">",
        "<IMG DYNSRC=\"javascript:alert('XSS')\">",
        "<IMG LOWSRC=\"javascript:alert('XSS')\">",
        "<img srcset=\"x.png 1x, javascript:alert(1) 2x\">",
        "<a href=\"javascript:alert(1)\"><img src=x></a>",
        "<a href=\"jav&#x41;script:alert(1)\">x</a>",
        "<a href=\"\u0001javascript:alert(1)\">x</a>",
        "<a href=\"javascript\u0000:alert(1)\">x</a>",
        "<a target=_blank href=https://x.test>x</a>",
        "<frameset onload=alert(1)>",
        "<keygen autofocus onfocus=alert(1)>",
        "<select><option><img src=x onerror=alert(1)></option></select>",
        "<a href=\"https://x.test\" style=\"color:red\" data-x=\"javascript:alert(1)\" formaction=\"javascript:alert(1)\">x</a>",
    };

    [Theory]
    [MemberData(nameof(XssVectors))]
    public void Vector_LeavesNothingExecutable(string vector)
    {
        var output = HtmlSanitizer.SanitizeHtml(vector);
        AssertSafe(output);
        // Sanitizing again changes nothing: the output parses back to the same tree.
        Assert.Equal(output, HtmlSanitizer.SanitizeHtml(output));
    }

    private static readonly string[] Executable =
        ["script", "style", "iframe", "frame", "frameset", "object", "embed", "applet", "base", "meta", "link",
         "noscript", "template", "svg", "math", "form", "input", "button", "textarea", "select", "isindex", "keygen",
         "video", "audio", "source", "marquee", "xmp", "title"];

    private static void AssertSafe(string output)
    {
        var body = HtmlParser.Parse("<!DOCTYPE html><body>" + output).Body!;
        foreach (var element in body.Descendants().OfType<Element>())
        {
            Assert.DoesNotContain(element.TagName, Executable);
            Assert.NotEqual(ElementNamespace.Svg, element.Namespace);
            Assert.NotEqual(ElementNamespace.MathMl, element.Namespace);
            foreach (var attribute in element.Attributes)
            {
                Assert.False(attribute.Name.StartsWith("on", StringComparison.OrdinalIgnoreCase), $"{attribute.Name} on {element.TagName}");
                string compact = new string(attribute.Value.Where(c => c > ' ').ToArray()).ToLowerInvariant();
                Assert.DoesNotContain("javascript:", compact);
                Assert.DoesNotContain("vbscript:", compact);
                Assert.False(compact.StartsWith("data:", StringComparison.Ordinal), attribute.Value);
                if (attribute.Name == "style")
                {
                    Assert.DoesNotContain("url", compact);
                    Assert.DoesNotContain("expression", compact);
                    Assert.DoesNotContain("\\", compact);
                }
            }
        }
        Assert.DoesNotContain(body.ChildNodes, n => n is Comment);
        Assert.DoesNotContain(body.Descendants().SelectMany(e => e.ChildNodes), n => n is Comment);
    }

    [Theory]
    [InlineData("<p>Hello <b>world</b></p>", "<p>Hello <b>world</b></p>")]
    [InlineData("<a href=\"https://x.test/a?b=1&amp;c=2\" title=t>x</a>", "<a href=\"https://x.test/a?b=1&amp;c=2\" title=\"t\">x</a>")]
    [InlineData("<a href=\"/relative\">x</a>", "<a href=\"/relative\">x</a>")]
    [InlineData("<a href=\"mailto:a@b.test\">m</a>", "<a href=\"mailto:a@b.test\">m</a>")]
    [InlineData("<img src=\"pic.png\" alt=\"A\" width=\"10\">", "<img src=\"pic.png\" alt=\"A\" width=\"10\">")]
    [InlineData("<table><tr><td colspan=2>1</td></tr></table>", "<table><tbody><tr><td colspan=\"2\">1</td></tr></tbody></table>")]
    [InlineData("<custom-tag>kept <b>text</b></custom-tag>", "kept <b>text</b>")]
    [InlineData("<font color=red>x</font>", "<font color=\"red\">x</font>")]
    [InlineData("<script>bad()</script>ok", "ok")]
    [InlineData("<a href=\"javascript:x\">text</a>", "<a>text</a>")]
    [InlineData("<span style=\"color: red; background-image: url(x); font-weight: bold\">x</span>", "<span style=\"color: red; font-weight: bold;\">x</span>")]
    [InlineData("<span style=\"color: rgb(1, 2, 3)\">x</span>", "<span style=\"color: rgb(1, 2, 3);\">x</span>")]
    [InlineData("<span style=\"position: fixed\">x</span>", "<span>x</span>")]
    [InlineData("<a href=\"https://x.test\" target=\"_blank\">x</a>", "<a href=\"https://x.test\" target=\"_blank\" rel=\"noopener noreferrer\">x</a>")]
    [InlineData("<p>a<!-- c -->b</p>", "<p>ab</p>")]
    [InlineData("<ul><li>1<li>2</ul>", "<ul><li>1</li><li>2</li></ul>")]
    public void Keeps_SafeMarkup(string input, string expected)
    {
        Assert.Equal(expected, HtmlSanitizer.SanitizeHtml(input));
    }

    [Fact]
    public void Options_CanBeChanged()
    {
        var sanitizer = new HtmlSanitizer { KeepChildrenOfRemovedElements = false, AllowComments = true };
        sanitizer.AllowedTags.Remove("img");
        sanitizer.AllowedAttributes.Add("data-id");
        Assert.Equal("<p data-id=\"7\">x<!-- note --></p>", sanitizer.Sanitize("<p data-id=7>x<!-- note --><img src=a.png></p><custom>gone</custom>"));
    }

    [Fact]
    public void AllowedTagsCannotReEnableScript()
    {
        var sanitizer = new HtmlSanitizer();
        sanitizer.AllowedTags.Add("script");
        sanitizer.AllowedTags.Add("svg");
        sanitizer.AllowedAttributes.Add("onclick");
        Assert.Equal("<p>x</p>", sanitizer.Sanitize("<script>a()</script><svg><g/></svg><p onclick=a()>x</p>"));
    }

    [Fact]
    public void DataImages_OnlyWhenAllowed()
    {
        const string png = "<img src=\"data:image/png;base64,iVBORw0KGgo=\">";
        Assert.Equal("<img>", HtmlSanitizer.SanitizeHtml(png));
        var sanitizer = new HtmlSanitizer { AllowDataImages = true };
        Assert.Equal(png, sanitizer.Sanitize(png));
        Assert.Equal("<img>", sanitizer.Sanitize("<img src=\"data:image/svg+xml;base64,PHN2Zz4=\">"));
        Assert.Equal("<a>x</a>", sanitizer.Sanitize("<a href=\"data:image/png;base64,iVBORw0KGgo=\">x</a>"));
    }

    [Fact]
    public void BaseUri_MakesLinksAbsolute()
    {
        var sanitizer = new HtmlSanitizer { BaseUri = new Uri("https://site.test/blog/") };
        Assert.Equal("<a href=\"https://site.test/blog/post\">p</a><img srcset=\"https://site.test/a.png 1x, https://site.test/blog/b.png 2x\">",
            sanitizer.Sanitize("<a href=post>p</a><img srcset=\"/a.png 1x, b.png 2x\">"));
    }

    [Fact]
    public void SanitizeChildren_WorksOnADocument()
    {
        var document = HtmlParser.Parse("<html><body><div onclick=x()><script>y()</script><p>z</p></div></body></html>");
        new HtmlSanitizer().SanitizeChildren(document.Body!);
        Assert.Equal("<div><p>z</p></div>", document.Body!.InnerHtml);
    }

    [Fact]
    public void DeepInput_DoesNotOverflow()
    {
        string html = string.Concat(Enumerable.Repeat("<div><custom>", 50_000)) + "x";
        var output = HtmlSanitizer.SanitizeHtml(html);
        Assert.Contains("x", output);
        Assert.DoesNotContain("custom", output);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    [InlineData(14)]
    [InlineData(303)]
    [InlineData(202)]
    [InlineData(101)]
    public void RandomMarkup_IsSafeAndStable(int seed)
    {
        var random = new Random(seed);
        string[] pieces =
        [
            "<script>", "</script>", "<svg>", "</svg>", "<math>", "<mtext>", "<style>", "</style>", "<img src=x onerror=a()>",
            "<a href=javascript:a()>", "</a>", "<p>", "</p>", "<table>", "<td>", "<tr>", "</table>", "<b>", "</b>", "<i>",
            "<!--", "-->", "<noscript>", "</noscript>", "<textarea>", "</textarea>", "<select>", "<option>", "<template>",
            "<div style=\"color:red;background:url(x)\">", "</div>", "<form>", "</form>", "\"", "'", "<", ">", "&lt;", "text ",
            "<custom>", "</custom>", "<title>", "<xmp>", "<iframe>", "<object>", "<foreignObject>", "<desc>", "<mglyph>",
        ];
        for (int round = 0; round < 5000; round++)
        {
            var sb = new System.Text.StringBuilder();
            int n = random.Next(1, 30);
            for (int i = 0; i < n; i++) sb.Append(pieces[random.Next(pieces.Length)]);
            var output = HtmlSanitizer.SanitizeHtml(sb.ToString());
            AssertSafe(output);
            string again = HtmlSanitizer.SanitizeHtml(output);
            Assert.True(output == again, $"input: {sb} output: {output} again: {again}");
        }
    }
}
