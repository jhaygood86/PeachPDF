using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>The public DOM's style sheet object model: sheets and rules that can be read and changed, constructed sheets and adopting them, and the sheet of a style element.</summary>
public class DomCssomTests
{
    private static Document Parse(string body) => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head></head><body>" + body + "</body></html>");

    [Fact]
    public void ASheet_ListsItsRulesAsTheirKinds()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@import url(x.css); a { color: red } @media print { b { top: 1px } } @font-face { font-family: F } @keyframes k { from { top: 0 } to { top: 1px } } @layer one, two; @namespace svg url(http://www.w3.org/2000/svg);");

        Assert.NotEmpty(sheet.CssRules);
        var kinds = sheet.CssRules.Select(rule => rule.GetType().Name).ToList();
        Assert.Contains("CssStyleRule", kinds);
        Assert.Contains("CssMediaRule", kinds);
        Assert.Contains("CssFontFaceRule", kinds);
        Assert.Contains("CssKeyframesRule", kinds);
        Assert.Contains("CssLayerStatementRule", kinds);
        Assert.Same(sheet.CssRules[1], sheet.CssRules[1]);
    }

    [Fact]
    public void AStyleRule_HasASelectorAndLiveDeclarations()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("a, b { color: red; margin: 1px !important }");
        var rule = (CssStyleRule)sheet.CssRules[0];

        Assert.Equal(CssRuleType.Style, rule.Type);
        Assert.Equal("a, b", rule.SelectorText);
        Assert.Equal("rgb(255, 0, 0)", rule.Style.GetPropertyValue("color"));
        Assert.Equal("important", rule.Style.GetPropertyPriority("margin"));

        rule.Style.SetProperty("color", "blue");
        rule.SelectorText = "p";
        Assert.Equal("rgb(0, 0, 255)", rule.Style.GetPropertyValue("color"));
        Assert.Contains("p {", sheet.ToCssText().Replace("\r", string.Empty));
        Assert.Contains("rgb(0, 0, 255)", sheet.ToCssText());
        Assert.Equal("rgb(0, 0, 255)", rule.Style.RemoveProperty("color"));
        Assert.Same(sheet, rule.ParentStyleSheet);
        Assert.Null(rule.ParentRule);
    }

    [Fact]
    public void InsertRuleAndDeleteRule_ChangeTheSheet_AndRefuseWhatCannotBe()
    {
        var sheet = new CssStyleSheet();
        sheet.InsertRule("a { top: 1px }");
        sheet.InsertRule("b { top: 2px }", 1);
        sheet.InsertRule("@media print { c { top: 3px } }", 0);

        Assert.Equal(3, sheet.CssRules.Length);
        Assert.IsType<CssMediaRule>(sheet.CssRules[0]);
        sheet.DeleteRule(0);
        Assert.Equal(2, sheet.CssRules.Length);
        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => sheet.DeleteRule(5)).Name);
        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => sheet.InsertRule("d { }", 9)).Name);
        Assert.Equal(DomException.SyntaxError, Assert.Throws<DomException>(() => sheet.InsertRule("@import url(x.css);")).Name);
    }

    [Fact]
    public void AGroupingRule_HasItsOwnRules_AndAMediaRuleItsQueries()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@media screen and (min-width: 10px), print { a { top: 0 } }");
        var media = (CssMediaRule)sheet.CssRules[0];

        Assert.Equal(2, media.Media.Length);
        Assert.Single(media.CssRules);
        media.InsertRule("b { top: 1px }", 1);
        Assert.Equal(2, media.CssRules.Length);
        Assert.Same(media, media.CssRules[0].ParentRule);
        media.DeleteRule(0);
        Assert.Single(media.CssRules);
    }

    [Fact]
    public async Task ConstructedSheets_TakeTheirMediaAndDisabledFlag_AndAreReplaced()
    {
        var sheet = new CssStyleSheet(new CssStyleSheetInit { Media = "print", Disabled = true });

        Assert.True(sheet.Disabled);
        Assert.Equal("print", sheet.Media.MediaText);
        Assert.Null(sheet.OwnerNode);
        Assert.Equal(sheet, await sheet.Replace("a { top: 1px }"));
        Assert.Contains("@media print", sheet.ToCssText());
        sheet.ReplaceSync("@import url(x.css); b { top: 2px }");
        Assert.Single(sheet.CssRules);
    }

    [Fact]
    public void AdoptingASheet_StylesTheDocumentAgainWhenItChanges()
    {
        var document = Parse("<p>x</p>");
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("p { color: red }");

        var before = document.Version;
        document.AdoptedStyleSheets = [sheet];
        Assert.True(document.Version > before);
        Assert.Contains("rgb(255, 0, 0)", sheet.ToCssText(), StringComparison.Ordinal);

        var afterAdopt = document.Version;
        sheet.InsertRule("b { top: 1px }");
        Assert.True(document.Version > afterAdopt);
        Assert.Contains("b {", sheet.ToCssText());

        var afterInsert = document.Version;
        sheet.Disabled = true;
        Assert.True(document.Version > afterInsert);
        Assert.Same(sheet, document.AdoptedStyleSheets[0]);
    }

    [Fact]
    public void ASheetThatIsNotConstructed_CannotBeAdopted()
    {
        var document = Parse("<style>p { top: 1px }</style>");
        var sheet = document.StyleSheets[0];

        Assert.Equal(DomException.NotAllowedError, Assert.Throws<DomException>(() => document.AdoptedStyleSheets = [sheet]).Name);
        Assert.Equal(DomException.NotAllowedError, ((DomException)Record.Exception(() => { _ = sheet.Replace("a {}"); })!).Name);
    }

    [Fact]
    public void TheSheetOfAStyleElement_IsMadeFromItsText_AndANewOneWhenTheTextChanges()
    {
        var document = Parse("<style id=s>p { top: 1px } b { top: 2px }</style><div id=d></div>");
        var style = document.GetElementById("s")!;
        var sheet = style.Sheet!;

        Assert.Same(sheet, style.Sheet);
        Assert.Same(style, sheet.OwnerNode);
        Assert.Equal(2, sheet.CssRules.Length);
        Assert.Equal(1, document.StyleSheets.Length);
        Assert.Null(document.GetElementById("d")!.Sheet);
        Assert.Null(document.CreateElement("style").Sheet);

        sheet.DeleteRule(0);
        Assert.Single(sheet.CssRules);
        Assert.DoesNotContain("p {", sheet.ToCssText());

        style.TextContent = "i { top: 3px }";
        Assert.NotSame(sheet, style.Sheet);
        Assert.Single(style.Sheet!.CssRules);
    }
}
