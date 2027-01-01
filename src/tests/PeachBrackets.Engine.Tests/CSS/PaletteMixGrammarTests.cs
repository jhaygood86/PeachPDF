namespace PeachBrackets.Engine.Tests.CSS
{
    using PeachBrackets.Css;
    using PeachBrackets.Html.Parse;
    using Xunit;

    public class PaletteMixGrammarTests
    {
        private static ParsedPaletteMix? Parse(string value) =>
            PaletteMixGrammar.TryParse(CssValueParser.GetCssTokens(value));

        [Fact]
        public void Parses_SpaceAndTwoOperands()
        {
            var mix = Parse("palette-mix(in oklab, normal, --brand)");
            Assert.NotNull(mix);
            Assert.Equal("oklab", mix!.ColorSpace);
            Assert.Null(mix.HueMethod);
            Assert.Equal("normal", mix.Operands[0].Palette);
            Assert.Null(mix.Operands[0].Percentage);
            Assert.Equal("--brand", mix.Operands[1].Palette);
        }

        [Fact]
        public void Parses_MixedCaseSpaceAndKeywords()
        {
            // CSS keywords are case-insensitive; the space/hue names must still parse (and later map).
            var mix = Parse("palette-mix(in OKLCH LONGER HUE, --a, --b)");
            Assert.NotNull(mix);
            Assert.Equal("OKLCH", mix!.ColorSpace);
            Assert.Equal("LONGER", mix.HueMethod);
        }

        [Fact]
        public void Parses_PercentagesAndPolarHueMethod()
        {
            var mix = Parse("palette-mix(in lch longer hue, --a 25%, --b 75%)");
            Assert.NotNull(mix);
            Assert.Equal("lch", mix!.ColorSpace);
            Assert.Equal("longer", mix.HueMethod);
            Assert.Equal(25, mix.Operands[0].Percentage);
            Assert.Equal(75, mix.Operands[1].Percentage);
        }

        [Theory]
        [InlineData("palette-mix(in oklab dark 60%, light 40%)")]  // no comma after the method
        [InlineData("palette-mix(in oklab, dark -10%)")]           // percentage below 0
        [InlineData("palette-mix(in oklab, dark 150%, light)")]    // percentage above 100
        [InlineData("palette-mix(in oklab, dark, , light)")]       // empty operand
        [InlineData("palette-mix()")]                              // no operand
        [InlineData("palette-mix(in bogus, --a, --b)")]            // unknown space
        [InlineData("palette-mix(in srgb longer hue, --a, --b)")]  // hue method on rectangular space
        [InlineData("palette-mix(in lch longer, --a, --b)")]       // hue method missing trailing 'hue'
        [InlineData("palette-mix(in oklab, 5px, --b)")]            // non-palette operand
        [InlineData("not-a-mix(in oklab, --a, --b)")]              // wrong function name
        public void Rejects_Malformed(string value)
        {
            Assert.Null(Parse(value));
        }

        [Theory]
        [InlineData("palette-mix(in oklab, --a)", 1)]
        [InlineData("palette-mix(--a, --b)", 2)]
        [InlineData("palette-mix(in oklab, --a, --b, --c)", 3)]
        [InlineData("palette-mix(in oklab, 30% --a, --b)", 2)]
        public void Parses_AnyNumberOfOperandsAndAnOmittedMethod(string value, int count)
        {
            var mix = Parse(value);
            Assert.NotNull(mix);
            Assert.Equal("oklab", mix!.ColorSpace);
            Assert.Equal(count, mix.Operands.Count);
        }

        [Theory]
        [InlineData("palette-mix(          light 30%, dark)", "palette-mix(light 30%, dark 70%)")]
        [InlineData("palette-mix(in oklab, 30% light, dark)", "palette-mix(light 30%, dark 70%)")]
        [InlineData("palette-mix(in srgb, light 50%, dark 50%)", "palette-mix(in srgb, light, dark)")]
        [InlineData("palette-mix(in srgb, light 50%, dark 40%)", "palette-mix(in srgb, light 50%, dark 40%)")]
        [InlineData("palette-mix(in srgb, dark 100%)", "palette-mix(in srgb, dark)")]
        [InlineData("palette-mix(in srgb, dark 50%, light, --foo)", "palette-mix(in srgb, dark 50%, light 25%, --foo 25%)")]
        [InlineData("palette-mix(in srgb, dark, light, --foo)", "palette-mix(in srgb, dark, light, --foo)")]
        [InlineData("palette-mix(in xyz, light 10%, dark)", "palette-mix(in xyz-d65, light 10%, dark 90%)")]
        [InlineData("palette-mix(in oklch shorter hue, light 10%, dark)", "palette-mix(in oklch, light 10%, dark 90%)")]
        [InlineData("palette-mix(in oklch longer hue, light 10%, dark)", "palette-mix(in oklch longer hue, light 10%, dark 90%)")]
        [InlineData("palette-mix(palette-mix(in srgb, light 30%, normal) 20%, dark)", "palette-mix(palette-mix(in srgb, light 30%, normal 70%) 20%, dark 80%)")]
        public void Serializes_Canonically(string value, string expected)
        {
            Assert.Equal(expected, PaletteMixGrammar.Serialize(Parse(value)!));
        }
    }
}
