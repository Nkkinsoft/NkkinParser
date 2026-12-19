using NkkinParser.Extraction;
using Xunit;

namespace NkkinParser.Tests;

/// <summary>ExtractForms / ReadForm: fields, values and the pairs a browser would submit.</summary>
public class FormTests
{
    private const string Page = """
        <base href="https://shop.example/catalog/">
        <form id=search action="/search" method=GET>
          <input name=q value="red shoes">
          <select name=size><option>S</option><option value=m selected>Medium</option><option>L</option></select>
          <select name=color><option disabled>pick</option><option>red</option><option>blue</option></select>
          <select name=tags multiple><option selected>a</option><option>b</option><option selected value=c>C</option></select>
          <input type=checkbox name=sale checked><input type=checkbox name=new value=yes>
          <input type=radio name=sort value=price><input type=radio name=sort value=date checked>
          <input type=hidden name=_charset_>
          <input type=text name=off disabled value=x>
          <fieldset disabled><input name=alsooff value=y></fieldset>
          <input value=noname>
          <textarea name=note>line one
        line two</textarea>
          <input type=file name=upload>
          <button name=go value=1>Search</button>
          <input type=submit name=go2 value=Go>
          <input type=image name=map src=m.png>
          <button type=button name=noop>No</button>
        </form>
        <input name=outside form=search value=o>
        <form id=login method=post action="login?next=/" enctype="multipart/form-data">
          <input name=user><input type=password name=pass>
          <datalist id=d><option value=x></option><input name=inlist value=z></datalist>
        </form>
        """;

    private static Document Doc() => HtmlParser.Parse(Page);

    [Fact]
    public void FormsAreRead_WithResolvedActionMethodAndEncoding()
    {
        var forms = Doc().ExtractForms();
        Assert.Equal(2, forms.Length);
        Assert.Equal("search", forms[0].Id);
        Assert.Equal("https://shop.example/search", forms[0].Action!.AbsoluteUri);
        Assert.Equal("get", forms[0].Method);
        Assert.Equal("application/x-www-form-urlencoded", forms[0].EncodingType);
        Assert.Equal("https://shop.example/catalog/login?next=/", forms[1].Action!.AbsoluteUri);
        Assert.Equal("post", forms[1].Method);
        Assert.Equal("multipart/form-data", forms[1].EncodingType);
    }

    [Fact]
    public void Fields_KnowTheirKindValueAndState()
    {
        var form = Doc().ExtractForms()[0];
        Assert.Equal("red shoes", form["q"]!.Value);
        Assert.Equal(FormFieldKind.Select, form["size"]!.Kind);
        Assert.Equal("m", form["size"]!.Value);
        Assert.Equal(["S", "m", "L"], form["size"]!.Options.Select(o => o.Value));
        Assert.Equal("Medium", form["size"]!.Options[1].Label);
        Assert.Equal("red", form["color"]!.Value); // first enabled option when none is selected
        Assert.Equal("select-multiple", form["tags"]!.Type);
        Assert.Equal("on", form["sale"]!.Value);
        Assert.True(form["sale"]!.IsChecked);
        Assert.True(form["off"]!.IsDisabled);
        Assert.True(form["alsooff"]!.IsDisabled);
        Assert.Equal("line one\nline two", form["note"]!.Value);
        Assert.Equal(FormFieldKind.File, form["upload"]!.Kind);
        Assert.Equal("o", form["outside"]!.Value); // form="search" from outside the form
        Assert.Null(form["user"]);
    }

    [Fact]
    public void Submission_FollowsTheBrowserRules()
    {
        var pairs = Doc().ExtractForms()[0].GetSubmission();
        Assert.Equal(
            [
                "q=red shoes", "size=m", "color=red", "tags=a", "tags=c", "sale=on", "sort=date", "_charset_=UTF-8",
                "note=line one\nline two", "upload=", "outside=o",
            ],
            pairs.Select(p => $"{p.Key}={p.Value}"));
    }

    [Fact]
    public void Submission_WithSubmitterAndOverrides()
    {
        var form = Doc().ExtractForms()[0];
        var values = new Dictionary<string, string?> { ["q"] = "blue boots", ["tags"] = "b", ["sale"] = null, ["page"] = "2" };
        var pairs = form.GetSubmission(values, submitter: "go").Select(p => $"{p.Key}={p.Value}").ToList();
        Assert.Contains("q=blue boots", pairs);
        Assert.Contains("tags=b", pairs);
        Assert.DoesNotContain("tags=a", pairs);
        Assert.DoesNotContain(pairs, p => p.StartsWith("sale="));
        Assert.Contains("go=1", pairs);
        Assert.DoesNotContain(pairs, p => p.StartsWith("go2="));
        Assert.Equal("page=2", pairs[^1]); // new names go at the end

        var image = form.GetSubmission(submitter: "map").Select(p => p.Key).ToList();
        Assert.Contains("map.x", image);
        Assert.Contains("map.y", image);
    }

    [Fact]
    public void UrlEncoding_And_GetRequestUri()
    {
        var form = HtmlParser.Parse("<base href='https://x.example/a'><form action='/s?old=1'><input name=q value='a b&c/é'><input name=n value=1></form>")
            .ExtractForms()[0];
        Assert.Equal("q=a+b%26c%2F%C3%A9&n=1", form.ToUrlEncoded());
        Assert.Equal("https://x.example/s?q=a+b%26c%2F%C3%A9&n=1", form.GetRequestUri()!.AbsoluteUri);
    }

    [Fact]
    public void DatalistControls_AreNotSubmitted()
    {
        var login = Doc().ExtractForms()[1];
        Assert.Equal(["user", "pass"], login.GetSubmission().Select(p => p.Key));
    }

    [Fact]
    public void ReadForm_RejectsOtherElements()
    {
        var doc = Doc();
        Assert.Equal("login", doc.GetElementById("login")!.ReadForm().Id);
        Assert.Throws<ArgumentException>(() => doc.QuerySelector("input")!.ReadForm());
    }
}
