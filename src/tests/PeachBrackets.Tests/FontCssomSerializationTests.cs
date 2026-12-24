using PeachBrackets.Dom;

namespace PeachBrackets.Tests;

/// <summary>What the object model says of the font-related rules and declarations a sheet holds, as the standard serializes them.</summary>
public class FontCssomSerializationTests
{
    private static CssStyleSheet Sheet(string css)
    {
        var sheet = new CssStyleSheet();
        sheet.ReplaceSync(css);
        return sheet;
    }

    [Fact]
    public void AFontFeatureValuesRule_HasItsOwnType()
    {
        var rule = Assert.Single(Sheet("@font-feature-values Foo { @styleset { nice: 1 } }").CssRules);
        Assert.Equal(CssRuleType.FontFeatureValues, rule.Type);
    }

    [Fact]
    public void AFontFeatureValuesRule_SerializesOnlyTheDeclarationsThatRegister()
    {
        // A name that starts with a digit, a negative number and a name that needs escaping: the first two are not valid and are left out, the
        // last keeps its escape so the text parses back to the same name.
        var rule = Assert.Single(Sheet("@font-feature-values Foo { @styleset { nice: 1 2; 9bad: 1; neg: 1 -1; ok-two: 3; a\\.b: 4; } @swash { x: 1 } }").CssRules);
        Assert.Equal("@font-feature-values Foo { @styleset { nice: 1 2; ok-two: 3; a\\.b: 4; } @swash { x: 1; } }", rule.CssText);
    }

    [Fact]
    public void ABlockWithNoValidDeclaration_SerializesEmpty()
    {
        var rule = Assert.Single(Sheet("@font-feature-values Bar { @styleset { 1x: 2 } }").CssRules);
        Assert.Equal("@font-feature-values Bar { @styleset {  } }", rule.CssText);
    }

    [Fact]
    public void ControlAndHyphenNames_AreEscapedAsIdentifiers()
    {
        var rule = Assert.Single(Sheet("@font-feature-values Foo { @styleset { \\1 x: 1; -a_b: 2; \\- : 3; } }").CssRules);
        Assert.Contains("\\1 x: 1;", rule.CssText);
        Assert.Contains("-a_b: 2;", rule.CssText);
    }

    [Fact]
    public void TheFontShorthand_OmitsALineHeightItWasNotGiven()
    {
        var rule = Assert.Single(Sheet("a { font: xx-large serif }").CssRules);
        Assert.Equal("a { font: xx-large serif }", rule.CssText);
    }

    [Fact]
    public void TheFontShorthand_KeepsALineHeightItWasGiven()
    {
        var rule = Assert.Single(Sheet("a { font: 12px/1.5 serif }").CssRules);
        Assert.Equal("a { font: 12px / 1.5 serif }", rule.CssText);
    }

    [Theory]
    [InlineData("palette-mix(in oklab, normal 50%, --a 50%)", "palette-mix(normal, --a)")]
    [InlineData("palette-mix(in oklab, normal, --a)", "palette-mix(normal, --a)")]
    [InlineData("palette-mix(in xyz, normal, --a)", "palette-mix(in xyz-d65, normal, --a)")]
    [InlineData("palette-mix(in srgb, normal, --a)", "palette-mix(in srgb, normal, --a)")]
    [InlineData("palette-mix(in srgb, 30% normal, --a)", "palette-mix(in srgb, normal 30%, --a 70%)")]
    [InlineData("palette-mix(in srgb, normal, --a 100%)", "palette-mix(in srgb, normal 0%, --a 100%)")]
    [InlineData("palette-mix(in oklch longer hue, normal, --a, --b)", "palette-mix(in oklch longer hue, normal, --a, --b)")]
    [InlineData("palette-mix(normal)", "palette-mix(normal)")]
    public void APaletteMix_IsSerializedCanonically(string written, string expected)
    {
        var rule = Assert.Single(Sheet("a { font-palette: " + written + " }").CssRules);
        Assert.Equal("a { font-palette: " + expected + " }", rule.CssText);
    }

    [Theory]
    [InlineData("palette-mix(in srgb longer hue, normal, --a)")]
    [InlineData("palette-mix(in srgb, normal 120%, --a)")]
    [InlineData("palette-mix(in srgb, normal -1%, --a)")]
    [InlineData("palette-mix(in srgb)")]
    public void AnInvalidPaletteMix_IsDropped(string written)
    {
        var rule = Assert.Single(Sheet("a { font-palette: " + written + " }").CssRules);
        Assert.Equal("a { }", rule.CssText);
    }
}
