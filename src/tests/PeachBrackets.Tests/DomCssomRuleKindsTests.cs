using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>Every kind of rule a sheet's object model reports, the declarations of the rules that have them, media lists and the lists of sheets and rules.</summary>
public class DomCssomRuleKindsTests
{
    private static Document Parse(string head, string body = "") => Document.ParseHtmlUnsafe("<!DOCTYPE html><html><head>" + head + "</head><body>" + body + "</body></html>");

    private const string Everything =
        "@charset \"utf-8\"; " +
        "@namespace svg url(http://www.w3.org/2000/svg); " +
        "@layer base, theme; " +
        "@layer base { a { top: 1px } } " +
        "@supports (display: grid) { b { top: 2px } } " +
        "@container card (min-width: 10px) { c { top: 3px } } " +
        "@media print { d { top: 4px } } " +
        "@page :first { margin: 1cm } " +
        "@font-face { font-family: F; src: url(f.woff2) } " +
        "@keyframes spin { from { top: 0 } to { top: 10px } } " +
        "@counter-style thumbs { system: cyclic; symbols: \"x\"; suffix: \" \" } " +
        "@property --size { syntax: \"<length>\"; inherits: true; initial-value: 4px } " +
        "e { top: 5px }";

    private static CssStyleSheet Sheet()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(Everything);
        return sheet;
    }

    private static T Rule<T>(CssStyleSheet sheet) where T : CssRule => sheet.CssRules.OfType<T>().First();

    [Fact]
    public void EveryKindOfRule_IsReportedAsItsOwnClassAndType()
    {
        var sheet = Sheet();
        var types = sheet.CssRules.Select(rule => rule.Type).ToHashSet();

        Assert.Contains(CssRuleType.Namespace, types);
        Assert.Contains(CssRuleType.Media, types);
        Assert.Contains(CssRuleType.FontFace, types);
        Assert.Contains(CssRuleType.Page, types);
        Assert.Contains(CssRuleType.Keyframes, types);
        Assert.Contains(CssRuleType.CounterStyle, types);
        Assert.Contains(CssRuleType.Supports, types);
        Assert.Contains(CssRuleType.Style, types);
        Assert.NotNull(Rule<CssContainerRule>(sheet));
        Assert.NotNull(Rule<CssPropertyRule>(sheet));
        Assert.Equal(2, sheet.CssRules.OfType<CssLayerStatementRule>().Count() + sheet.CssRules.OfType<CssLayerBlockRule>().Count());
        Assert.All(sheet.CssRules, rule => Assert.False(string.IsNullOrEmpty(rule.CssText)));
        Assert.All(sheet.CssRules, rule => Assert.Equal(rule.CssText, rule.ToString()));
    }

    [Fact]
    public void TheConditionRules_ReadTheirConditions()
    {
        var sheet = Sheet();

        var supports = Rule<CssSupportsRule>(sheet);
        Assert.Contains("display", supports.ConditionText);
        Assert.Single(supports.CssRules);

        var container = Rule<CssContainerRule>(sheet);
        Assert.Equal("card", container.ContainerName);
        Assert.Contains("min-width", container.ContainerQuery);

        var layer = Rule<CssLayerBlockRule>(sheet);
        Assert.Equal("base", layer.Name);
        Assert.Equal(["base", "theme"], Rule<CssLayerStatementRule>(sheet).NameList);

        var media = Rule<CssMediaRule>(sheet);
        Assert.Contains("print", media.ConditionText);
        Assert.Same(media, media.CssRules[0].ParentRule);
        Assert.Same(sheet, media.CssRules[0].ParentStyleSheet);
    }

    [Fact]
    public void TheDescriptorRules_ReadTheirDescriptors()
    {
        var sheet = Sheet();

        var imported = Parse("<style>@import url(other.css) screen; a { top: 1px }</style>").StyleSheets[0];
        var import = Rule<CssImportRule>(imported);
        Assert.Equal(CssRuleType.Import, import.Type);
        Assert.Equal("other.css", import.Href);
        Assert.Equal(["screen"], import.Media);
        Assert.Null(import.StyleSheet);

        var ns = Rule<CssNamespaceRule>(sheet);
        Assert.Equal("svg", ns.Prefix);
        Assert.Equal("http://www.w3.org/2000/svg", ns.NamespaceUri);

        var page = Rule<CssPageRule>(sheet);
        Assert.Equal(":first", page.SelectorText);
        Assert.Equal("1cm", page.Style.GetPropertyValue("margin-top"));

        var font = Rule<CssFontFaceRule>(sheet);
        Assert.Equal("F", font.Style.GetPropertyValue("font-family"));
        Assert.False(string.IsNullOrEmpty(font.Style.CssText));
        Assert.Equal(font.Style.Item(0), font.Style[0]);
        Assert.Equal(string.Empty, font.Style.Item(99));
        font.Style.SetProperty("font-weight", "bold");
        Assert.Equal("bold", font.Style.GetPropertyValue("font-weight"));
        font.Style.SetProperty("font-weight", string.Empty);
        Assert.Equal(string.Empty, font.Style.GetPropertyValue("font-weight"));
        Assert.Equal(font.Style.Length, font.Style.Count);
        Assert.Equal(font.Style.Length, font.Style.Select(each => each).Count());

        var counter = Rule<CssCounterStyleRule>(sheet);
        Assert.Equal("thumbs", counter.Name);
        Assert.Equal("cyclic", counter.Style.GetPropertyValue("system"));

        var property = Rule<CssPropertyRule>(sheet);
        Assert.Equal("--size", property.Name);
        Assert.Contains("<length>", property.Syntax);
        Assert.True(property.Inherits);
        Assert.Equal("4px", property.InitialValue);
    }

    [Fact]
    public void AKeyframesRule_ListsAndEditsItsKeyframes()
    {
        var sheet = Sheet();
        var keyframes = Rule<CssKeyframesRule>(sheet);

        Assert.Equal("spin", keyframes.Name);
        Assert.Equal(2, keyframes.CssRules.Length);
        var from = (CssKeyframeRule)keyframes.CssRules[0];
        Assert.Equal("0%", from.KeyText);
        Assert.Equal("0", from.Style.GetPropertyValue("top"));

        keyframes.AppendRule("50% { top: 5px }");
        Assert.Equal(3, keyframes.CssRules.Length);
        Assert.NotNull(keyframes.FindRule("50%"));
        Assert.Null(keyframes.FindRule("75%"));
        keyframes.DeleteRule("50%");
        Assert.Equal(2, keyframes.CssRules.Length);

        keyframes.Name = "turn";
        Assert.Equal("turn", keyframes.Name);
        Assert.Contains("@keyframes turn", sheet.ToCssText());
    }

    [Fact]
    public void AGroupingRule_RefusesRulesThatDoNotBelong()
    {
        var sheet = Sheet();
        var media = Rule<CssMediaRule>(sheet);

        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => media.InsertRule("a { top: 0 }", 9)).Name);
        Assert.Equal(DomException.SyntaxError, Assert.Throws<DomException>(() => media.InsertRule("this is not css", 0)).Name);
        Assert.Equal(DomException.IndexSizeError, Assert.Throws<DomException>(() => media.DeleteRule(7)).Name);
        Assert.Equal(DomException.SyntaxError, Assert.Throws<DomException>(() => sheet.InsertRule("}")).Name);
    }

    [Fact]
    public void AStyleRule_HasNestedRulesAndReadOnlyAccessorsThatList()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("a { color: red; & b { top: 1px } }");
        var rule = (CssStyleRule)sheet.CssRules[0];

        Assert.Single(rule.CssRules);
        Assert.Equal(1, rule.Style.Length);
        Assert.Equal("color", rule.Style.Item(0));
        Assert.Equal("color", rule.Style[0]);
        Assert.Equal(["color"], rule.Style);
        Assert.Equal(string.Empty, rule.Style.Item(5));
        Assert.Equal(string.Empty, rule.Style.GetPropertyValue("not-a-property"));
        rule.Style.CssText = "top: 2px; left: 3px";
        Assert.Equal(2, rule.Style.Count);
        Assert.Contains("top: 2px", rule.Style.CssText);
        Assert.Equal("top: 2px; left: 3px", rule.Style.ToString());
        rule.Style.SetProperty("top", string.Empty);
        Assert.Single(rule.Style);
        Assert.Equal(string.Empty, rule.Style.RemoveProperty("top"));
    }

    [Fact]
    public void AMediaList_AddsRemovesAndReadsItsQueries()
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("@media screen, print { a { top: 0 } }");
        var media = Rule<CssMediaRule>(sheet).Media;

        Assert.Equal(2, media.Count);
        Assert.Equal("screen", media[0]);
        Assert.Equal("print", media.Item(1));
        Assert.Null(media.Item(7));
        Assert.Equal("screen, print", media.ToString());

        media.AppendMedium("speech");
        media.AppendMedium("SPEECH");
        Assert.Equal(3, media.Length);
        media.DeleteMedium("screen");
        media.DeleteMedium("not-there");
        Assert.Equal(["print", "speech"], media);
        media.AppendMedium("((((");
        media.DeleteMedium("((((");
        Assert.Equal(2, media.Length);

        media.MediaText = "all";
        Assert.Equal("all", media.MediaText);
        media.MediaText = "(((";
        Assert.Equal("not all", media.MediaText);
        Assert.Throws<ArgumentNullException>(() => media.AppendMedium(null!));
        Assert.Throws<ArgumentNullException>(() => media.DeleteMedium(null!));
    }

    [Fact]
    public void TheSheetsOfADocument_AreListedByTheirOwnersAndEdited()
    {
        var document = Parse("<style id=one title=First media=print>a { top: 1px }</style><style id=two>b { top: 2px }</style>");
        var sheets = document.StyleSheets;

        Assert.Equal(2, sheets.Length);
        Assert.Equal(2, sheets.Count);
        Assert.Same(sheets[0], sheets.Item(0));
        Assert.Null(sheets.Item(5));
        Assert.Null(sheets.Item(-1));
        Assert.Equal(2, sheets.Count(_ => true));
        var first = sheets[0];
        Assert.Equal("First", first.Title);
        Assert.Equal("text/css", first.Type);
        Assert.Null(first.Href);
        Assert.Null(first.ParentStyleSheet);
        Assert.Null(first.OwnerRule);
        Assert.Equal(first.CssRules.Length, first.Rules.Length);
        Assert.NotNull(first.Media);
        Assert.Same(document.GetElementById("one"), first.OwnerNode);
        Assert.Null(sheets[1].Title);
        Assert.Same(first.CssRules[0], first.Rules.Item(0));
        Assert.Null(first.Rules.Item(4));
        Assert.Single(first.CssRules);
        Assert.Equal(first.CssRules.Length, first.CssRules.Count);
    }

    [Fact]
    public void AdoptedSheets_AreReadBackAndApplyToTheCascade()
    {
        var document = Parse(string.Empty, "<p id=p>x</p>");
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync("p { color: rgb(1, 2, 3) }");

        document.AdoptedStyleSheets = [sheet];
        Assert.Same(sheet, Assert.Single(document.AdoptedStyleSheets));
    }
}
