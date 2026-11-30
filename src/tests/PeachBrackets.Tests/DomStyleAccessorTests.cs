using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The typed accessors of CssStyleDeclaration and the table of property names, which are made from css-properties.json.</summary>
public class DomStyleAccessorTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void ALonghandAndAShorthand_ReadAndWriteTheDeclaration()
    {
        var document = Parse("<p id=a></p>");
        var a = document.GetElementById("a")!;

        a.Style.BackgroundColor = "red";
        a.Style.Margin = "1px 2px";
        a.Style.Float = "left";

        Assert.Equal("red", a.Style.BackgroundColor);
        Assert.Equal("1px 2px", a.Style.GetPropertyValue("margin"));
        Assert.Equal("left", a.GetAttribute("style")!.Contains("float: left") ? "left" : "?");
        a.Style.BackgroundColor = string.Empty;
        Assert.Equal(string.Empty, a.Style.BackgroundColor);
    }

    [Fact]
    public void AStyleRule_HasTheSameAccessors()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("p { top: 1px }");
        var style = ((CssStyleRule)sheet.CssRules[0]).Style;

        Assert.Equal("1px", style.Top);
        style.Top = "2px";
        Assert.Contains("2px", sheet.ToCssText());
    }

    [Fact]
    public void TheTable_NamesEachPropertyOnceWithTheNameAScriptWrites()
    {
        var all = CssPropertyNames.All;

        Assert.Equal(all.Count, all.Select(p => p.CssName).Distinct().Count());
        Assert.Contains(all, p => p is { CssName: "background-color", ScriptName: "backgroundColor", IsShorthand: false });
        Assert.Contains(all, p => p is { CssName: "float", ScriptName: "cssFloat" });
        Assert.Contains(all, p => p is { CssName: "margin", IsShorthand: true });
        Assert.DoesNotContain(all, p => p.CssName.StartsWith("-peachpdf-", StringComparison.Ordinal));
    }
}
