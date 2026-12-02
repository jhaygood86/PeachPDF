using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's DomTokenList (classList) and CssStyleDeclaration (an element's style): live views that read and write the attribute.</summary>
public class DomTokenListAndStyleTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void ClassList_ReadsTheTokensOnce_AndWritesTheAttributeBack()
    {
        var document = Parse("<p id=a class='x  y x'></p>");
        var a = document.GetElementById("a")!;
        var list = a.ClassList;

        Assert.Same(list, a.ClassList);
        Assert.Equal(["x", "y"], list);
        Assert.Equal(("x  y x", 2, "y"), (list.Value, list.Length, list[1]));
        Assert.Null(list.Item(2));

        list.Add("z", "x");
        Assert.Equal("x y z", a.GetAttribute("class"));
        list.Remove("y");
        Assert.Equal("x z", a.GetAttribute("class"));
        Assert.True(list.Contains("z"));
    }

    [Fact]
    public void ToggleAndReplace_FollowTheStandard()
    {
        var document = Parse("<p id=a class='x y'></p>");
        var a = document.GetElementById("a")!;
        var list = a.ClassList;

        Assert.False(list.Toggle("x"));
        Assert.True(list.Toggle("x"));
        Assert.True(list.Toggle("x", force: true));
        Assert.False(list.Toggle("q", force: false));
        Assert.Equal("y x", a.GetAttribute("class"));

        Assert.True(list.Replace("y", "x"));
        Assert.Equal("x", a.GetAttribute("class"));
        Assert.False(list.Replace("nope", "z"));
    }

    [Fact]
    public void ABadToken_IsRefused_AndNothingIsAdded()
    {
        var document = Parse("<p id=a></p>");
        var list = document.GetElementById("a")!.ClassList;

        Assert.Equal(DomException.SyntaxError, Assert.Throws<DomException>(() => list.Add("ok", "")).Name);
        Assert.Equal(DomException.InvalidCharacterError, Assert.Throws<DomException>(() => list.Add("a b")).Name);
        Assert.False(document.GetElementById("a")!.HasAttribute("class"));

        list.Remove("never");
        Assert.False(document.GetElementById("a")!.HasAttribute("class"));
    }

    [Fact]
    public void ATokenListOfAnotherAttribute_KnowsItsSupportedTokens()
    {
        var document = Parse("<a id=a rel='noopener'></a><div id=d></div>");
        var rel = document.GetElementById("a")!.GetTokenList("rel");

        Assert.True(rel.HasSupportedTokens);
        Assert.True(rel.Supports("NOREFERRER"));
        Assert.False(rel.Supports("friend"));
        Assert.Throws<InvalidOperationException>(() => document.GetElementById("d")!.ClassList.Supports("x"));
    }

    [Fact]
    public void Style_ReadsAndWritesTheStyleAttribute()
    {
        var document = Parse("<p id=a style='color: red; margin: 1px !important'></p>");
        var a = document.GetElementById("a")!;
        var style = a.Style;

        Assert.Same(style, a.Style);
        Assert.Equal(2, style.Length);
        Assert.Equal(("color", "red", "important"), (style.Item(0), style.GetPropertyValue("COLOR"), style.GetPropertyPriority("margin")));

        style.SetProperty("width", "10px");
        Assert.Equal("color: red; margin: 1px !important; width: 10px;", a.GetAttribute("style"));
        Assert.Equal("red", style.RemoveProperty("color"));
        style.SetProperty("margin", "");
        style.SetProperty("width", null);
        Assert.False(a.HasAttribute("style"));
    }

    [Fact]
    public void Style_DropsAValueTheHostRefuses_AndSetsCssText()
    {
        var document = Parse("<p id=a></p>");
        document.StyleHost = new RefusesBad();
        var a = document.GetElementById("a")!;

        a.Style.SetProperty("color", "bad");
        Assert.False(a.HasAttribute("style"));
        a.Style.SetProperty("color", "blue");
        a.Style.CssText = "top: 1px";
        Assert.Equal("top: 1px", a.GetAttribute("style"));
        a.Style.CssText = "  ";
        Assert.False(a.HasAttribute("style"));
    }

    [Fact]
    public void ComputedStyle_IsReadOnly_AndAsksTheHost()
    {
        var document = Parse("<p id=a></p>");
        document.StyleHost = new RefusesBad();
        var a = document.GetElementById("a")!;
        var computed = document.GetComputedStyle(a);

        Assert.True(computed.IsReadOnly);
        Assert.Equal("block", computed.GetPropertyValue("DISPLAY"));
        Assert.Equal(string.Empty, computed.GetPropertyValue("nothing"));
        computed.SetProperty("color", "red");
        Assert.False(a.HasAttribute("style"));
        Assert.Equal(0, computed.Length);
    }

    [Fact]
    public void ScriptNames_BecomeCssNames()
    {
        Assert.Equal("background-color", CssStyleDeclaration.ToCssName("backgroundColor"));
        Assert.Equal("float", CssStyleDeclaration.ToCssName("cssFloat"));
        Assert.Equal("-webkit-box-shadow", CssStyleDeclaration.ToCssName("webkitBoxShadow"));
        Assert.True(CssStyleDeclaration.KnowsProperty("color"));
        Assert.False(CssStyleDeclaration.KnowsProperty("not-a-property"));
    }

    private sealed class RefusesBad : IDocumentStyleHost
    {
        public bool SupportsDeclaration(string property, string value) => value != "bad";

        public string? GetComputedValue(Element element, string property) => property == "display" ? "block" : null;
    }
}
