using System.Text;
using Xunit;

namespace NkkinParser.Tests;

// The <meta> prescan skips other tags with their attributes, as the standard's prescan does, so markup
// that only looks like a <meta> inside an attribute value does not pick the encoding.
public class EncodingPrescanTests
{
    static EncodingPrescanTests()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static string Detect(string html) => EncodingDetector.Detect(Encoding.ASCII.GetBytes(html)).WebName;

    [Theory]
    [InlineData("<div title=\"<meta charset=iso-8859-2>\"></div><meta charset=windows-1251>", "windows-1251")]
    [InlineData("<img alt='<meta charset=koi8-r>'><meta charset=utf-8>", "utf-8")]
    [InlineData("<a href=x title=\"<meta charset=iso-8859-2>\">", "utf-8")]
    [InlineData("<!DOCTYPE html><html lang=en><head><meta charset=\"windows-1252\">", "windows-1252")]
    [InlineData("<?xml version=\"1.0\"?><meta http-equiv=Content-Type content=\"text/html; charset=windows-1250\">", "windows-1250")]
    [InlineData("</p foo=\"<meta charset=iso-8859-2>\"><meta charset=windows-1251>", "windows-1251")]
    [InlineData("<!-- <meta charset=iso-8859-2> --><meta charset=windows-1251>", "windows-1251")]
    [InlineData("<metal charset=iso-8859-2><meta charset=windows-1251>", "windows-1251")]
    [InlineData("<p a'b=\"<meta charset=iso-8859-2>\"><meta charset=windows-1251>", "windows-1251")]
    [InlineData("<META CHARSET=windows-1251>", "windows-1251")]
    [InlineData("<html><body>no meta here", "utf-8")]
    public void PrescanReadsOnlyRealMetaTags(string html, string expected)
    {
        Assert.Equal(expected, Detect(html));
    }
}
