using System.Linq;
using Microsoft.CodeAnalysis;

namespace PeachPDF.SourceGenerators.Tests
{
    /// <summary>The <c>cssom</c> block: PPG018 and the shape of <c>CssomProperties.g.cs</c>.</summary>
    public class GeneratorCssomTests
    {
        private static string Generated(string json) =>
            GeneratorTestHost.Run(json, StubSources.MinimalCssBoxAndSvgElement)
                .Results.Single().GeneratedSources
                .Single(s => s.HintName == "CssomProperties.g.cs").SourceText.ToString();

        [Fact]
        public void PPG018_Fires_When_Cssom_Block_Has_No_Converter()
        {
            var json = """
                {
                  "properties": [
                    { "name": "x", "inherited": false, "initialValue": null, "cssDataType": "length", "cssom": { "animatable": true } }
                  ]
                }
                """;

            var result = GeneratorTestHost.Run(json, StubSources.MinimalCssBoxAndSvgElement);

            Assert.Contains("PPG018", result.Diagnostics.Select(d => d.Id));
        }

        [Fact]
        public void Cssom_That_Is_Not_An_Object_Reports_Malformed_Json()
        {
            var json = """
                {
                  "properties": [
                    { "name": "x", "inherited": false, "initialValue": null, "cssDataType": "length", "cssom": "nope" }
                  ]
                }
                """;

            var result = GeneratorTestHost.Run(json, StubSources.MinimalCssBoxAndSvgElement);

            Assert.Contains("PPG001", result.Diagnostics.Select(d => d.Id));
        }

        [Fact]
        public void Emits_A_Property_Class_Whose_Inheritance_Comes_From_The_Entry()
        {
            var json = """
                {
                  "properties": [
                    { "name": "caption-side", "inherited": true, "initialValue": "top", "cssDataType": "length",
                      "cssom": { "converter": "Converters.CaptionSideConverter" } },
                    { "name": "border-top-color", "inherited": false, "initialValue": "currentcolor", "cssDataType": "length",
                      "cssom": { "converter": "Converters.CurrentColorConverter", "animatable": true, "registryAnimatable": true } }
                  ]
                }
                """;

            var source = Generated(json);

            Assert.Contains("internal sealed class CaptionSideProperty : Property", source);
            Assert.Contains("IValueConverter ValueGrammar =", source);
            Assert.Contains("Converters.CaptionSideConverter;", source);
            Assert.Contains("StyleConverter = ValueGrammar.OrDefault();", source);
            Assert.Contains(": base(\"caption-side\", PropertyFlags.Inherited)", source);
            Assert.Contains(": base(\"border-top-color\", PropertyFlags.Animatable)", source);
            Assert.Contains("AddLonghand(\"caption-side\", () => new CaptionSideProperty());", source);
            Assert.Contains("AddLonghand(\"border-top-color\", () => new BorderTopColorProperty(), true);", source);
        }

        [Fact]
        public void Emits_Every_Flag_And_The_Font_Registration_And_An_Explicit_Class_Name()
        {
            var json = """
                {
                  "properties": [
                    { "name": "-webkit-x", "inherited": true, "initialValue": "0", "cssDataType": "length",
                      "cssom": { "converter": "Converters.LengthConverter", "className": "CustomName",
                                 "hashless": true, "unitless": true, "animatable": true, "font": true } }
                  ]
                }
                """;

            var source = Generated(json);

            Assert.Contains("internal sealed class CustomName : Property", source);
            Assert.Contains("PropertyFlags.Inherited | PropertyFlags.Hashless | PropertyFlags.Unitless | PropertyFlags.Animatable", source);
            Assert.Contains("AddLonghand(\"-webkit-x\", () => new CustomName(), false, true);", source);
        }

        [Fact]
        public void Globals_None_Leaves_The_Grammar_Unwrapped_And_Still_Exposes_It()
        {
            var json = """
                {
                  "properties": [
                    { "name": "flex-grow", "inherited": false, "initialValue": "0", "cssDataType": "length",
                      "cssom": { "converter": "Converters.FlexGrowShrinkConverter", "globals": "none" } },
                    { "name": "opacity", "inherited": false, "initialValue": "1", "cssDataType": "length",
                      "cssom": { "converter": "Converters.OptionalPercentOrNumberConverter", "globals": "default" } }
                  ]
                }
                """;

            var source = Generated(json);

            Assert.Contains("Converters.FlexGrowShrinkConverter;", source);
            Assert.Contains("class FlexGrowProperty", source);
            var flexGrow = source.Substring(source.IndexOf("class FlexGrowProperty", System.StringComparison.Ordinal));
            flexGrow = flexGrow.Substring(0, flexGrow.IndexOf("internal FlexGrowProperty", System.StringComparison.Ordinal));
            Assert.Contains("StyleConverter = ValueGrammar;", flexGrow);
            Assert.DoesNotContain("OrDefault", flexGrow);

            var opacity = source.Substring(source.IndexOf("class OpacityProperty", System.StringComparison.Ordinal));
            opacity = opacity.Substring(0, opacity.IndexOf("internal OpacityProperty", System.StringComparison.Ordinal));
            Assert.Contains("StyleConverter = ValueGrammar.OrDefault();", opacity);
        }

        [Fact]
        public void Entries_Without_A_Cssom_Block_Emit_Only_The_Empty_Registration()
        {
            var json = """
                {
                  "properties": [
                    { "name": "x", "inherited": false, "initialValue": null, "cssDataType": "length" }
                  ]
                }
                """;

            var source = Generated(json);

            Assert.DoesNotContain("AddLonghand(", source);
            Assert.Contains("private void RegisterGeneratedLonghands()", source);
        }
    }
}

namespace PeachPDF.SourceGenerators.Tests
{
    /// <summary>The typed accessors of <c>CssStyleDeclaration</c> and the <c>CssPropertyNames</c> table, from <c>properties</c> and the top-level <c>shorthands</c>.</summary>
    public class GeneratorStyleDeclarationTests
    {
        private static string Generated(string json) =>
            GeneratorTestHost.Run(json, StubSources.MinimalCssBoxAndSvgElement)
                .Results.Single().GeneratedSources
                .Single(s => s.HintName == "CssStyleDeclaration.Properties.g.cs").SourceText.ToString();

        private const string Json = """
            {
              "shorthands": [ "background", "-webkit-text-stroke", "-prince-pdf-form-field-settings" ],
              "properties": [
                { "name": "background-color", "inherited": false, "initialValue": "transparent", "cssDataType": "length" },
                { "name": "float", "inherited": false, "initialValue": "none", "cssDataType": "length" },
                { "name": "-webkit-backdrop-filter", "inherited": false, "initialValue": "none", "cssDataType": "length" },
                { "name": "-peachpdf-pdf-tag-type", "inherited": false, "initialValue": "none", "cssDataType": "length" }
              ]
            }
            """;

        [Fact]
        public void Every_Property_And_Shorthand_Gets_A_Typed_Accessor()
        {
            var source = Generated(Json);

            Assert.Contains("public string BackgroundColor", source);
            Assert.Contains("GetPropertyValue(\"background-color\")", source);
            Assert.Contains("SetProperty(\"background-color\", value)", source);
            Assert.Contains("public string Background\r\n", source.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n"));
            Assert.Contains("public string WebkitTextStroke", source);
            Assert.Contains("public string WebkitBackdropFilter", source);
            Assert.Contains("public string Float", source);
        }

        [Fact]
        public void The_Table_Gives_The_Name_A_Script_Writes()
        {
            var source = Generated(Json);

            Assert.Contains("new(\"background-color\", \"backgroundColor\", false)", source);
            Assert.Contains("new(\"float\", \"cssFloat\", false)", source);
            Assert.Contains("new(\"-webkit-backdrop-filter\", \"webkitBackdropFilter\", false)", source);
            Assert.Contains("new(\"background\", \"background\", true)", source);
        }

        [Fact]
        public void The_Engines_Own_Vendor_Properties_Are_Left_Out()
        {
            var source = Generated(Json);

            Assert.DoesNotContain("peachpdf", source);
            Assert.DoesNotContain("prince", source);
        }

        [Fact]
        public void The_Same_Name_Is_Given_Once()
        {
            var json = """
                {
                  "shorthands": [ "background-color" ],
                  "properties": [ { "name": "background-color", "inherited": false, "initialValue": "transparent", "cssDataType": "length" } ]
                }
                """;

            // Once for the public declaration and once for the engine's own.
            Assert.Equal(2, Generated(json).Split("public string BackgroundColor").Length - 1);
        }
    }
}
