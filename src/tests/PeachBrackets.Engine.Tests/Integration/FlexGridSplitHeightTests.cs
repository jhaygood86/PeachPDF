using PeachBrackets.Engine.Tests.TestSupport;
using PeachBrackets.Html.Dom;
using PeachPDF;
using PeachPDF.Tests.TestSupport;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// A flex or grid container whose items' content splits across pages grows by the space the break leaves unused at the page foot
    /// (css-break-3 §5.3), so the content after it follows its last row. It kept its unpaginated height, and the block after it was drawn
    /// over the last row (issue #2552).
    /// </summary>
    public class FlexGridSplitHeightTests
    {
        private const string Short = "<div><table><tr><td>L1</td></tr><tr><td>L2</td></tr><tr><td>L3</td></tr></table></div>";

        private const string Tall = "<div><table><tr><td>R1</td></tr><tr><td>R2</td></tr><tr><td>R3</td></tr><tr><td>R4</td></tr><tr><td>R5</td></tr><tr><td>R6</td></tr><tr><td id='last'>R7</td></tr></table></div>";

        private static async Task<(CssBox Panel, CssBox LastRow, CssBox After)> LayOutAsync(string panelStyle, bool tallFirst)
        {
            var (root, _) = await PdfGeneratorLayoutHarness.LayoutAsync(
                "<!DOCTYPE html><html><head><style>@page { size: A4; margin: 10mm } body { margin: 0; font: 10pt Arial } " +
                $".panel {{ {panelStyle}; background: #fc8 }} .panel > div {{ flex: 1 }} " +
                "table { border-collapse: separate; border-spacing: 0; width: 100% } td { border: 0.2mm solid #000; height: 9mm }</style></head><body>" +
                "<div style='height:250mm'>spacer</div><div id='panel' class='panel'>" +
                (tallFirst ? Tall + Short : Short + Tall) +
                "</div><div id='after'>AFTER</div></body></html>",
                new PdfGenerateConfig(), BundledFonts.PinSansSerifAsync);

            return (LayoutHarness.FindById(root, "panel")!, LayoutHarness.FindById(root, "last")!, LayoutHarness.FindById(root, "after")!);
        }

        [Theory]
        [InlineData("display:flex", false)]
        [InlineData("display:flex", true)]
        [InlineData("display:grid;grid-template-columns:1fr 1fr", false)]
        [InlineData("display:grid;grid-template-columns:1fr 1fr", true)]
        public async Task TheBlockAfterASplitContainer_FollowsItsLastRow(string panelStyle, bool tallFirst)
        {
            var (panel, lastRow, after) = await LayOutAsync(panelStyle, tallFirst);

            Assert.True(lastRow.ActualBottom <= panel.ActualBottom + 0.01, $"panel ends at {panel.ActualBottom:F2}, its last row at {lastRow.ActualBottom:F2}");
            Assert.True(lastRow.ActualBottom <= after.Location.Y + 0.01, $"AFTER starts at {after.Location.Y:F2}, the last row ends at {lastRow.ActualBottom:F2}");
        }

        [Theory]
        [InlineData("<div style='display:flex;flex-direction:column'>{0}</div><div>w999_0</div>", "")]
        [InlineData("<div style='display:grid'>{0}</div><div>w999_0</div>", "")]
        [InlineData("<div style='display:grid;grid-template-columns:1fr'>{0}</div><div>w999_0</div>", "")]
        [InlineData("{0}<div>w999_0</div>", "body { display: flex; flex-direction: column }")]
        public async Task InAContainerThatStacksItsItems_WhatFollowsASplitTableIsNotDrawnOverIt(string body, string bodyStyle)
        {
            // Each item starts below the one before it. Measured at the container's top instead, the split inside the table was left out of
            // its height, and the totals after it were drawn over the repeated header and the block after the container over its last row.
            var rows = string.Concat(Enumerable.Range(1, 32).Select(i => $"<tr><td>w{i}_0</td><td>9.99</td></tr>"));
            var items = "<div><h1>w0_0</h1><p>w0_1</p></div>" +
                $"<table><thead><tr><th>Item</th><th>Price</th></tr></thead><tbody>{rows}</tbody></table><div>w998_0<br>w998_1</div>";
            var positions = await PaintedWords.PositionsAsync(
                "<!DOCTYPE html><html><head><style>@page { size: A4; margin: 10mm } body { margin: 0; font: 10pt/12pt sans-serif } " +
                $"td {{ height: 20pt }} {bodyStyle}</style></head><body>{string.Format(body, items)}</body></html>");

            var words = new[] { "w0_0", "w0_1" }.Concat(Enumerable.Range(1, 32).Select(i => $"w{i}_0")).Concat(["w998_0", "w998_1", "w999_0"]).ToList();
            Assert.True(positions[words[^1]].Page > 0, "fixture: the table has to split");
            for (var i = 1; i < words.Count; i++)
            {
                var (previous, next) = (positions[words[i - 1]], positions[words[i]]);
                Assert.True(next.Page > previous.Page || (next.Page == previous.Page && next.Y >= previous.Y + 10),
                    $"{words[i]} at page {next.Page} y {next.Y}, {words[i - 1]} at page {previous.Page} y {previous.Y}");
            }
        }

        [Theory]
        [InlineData("display:grid;grid-template-columns:1fr 1fr", "", 0, 26)]
        [InlineData("display:grid;grid-template-columns:1fr 1fr", "", 200, 26)]
        [InlineData("display:flex;flex-wrap:wrap", "flex:0 0 100%", 25, 20)]
        public async Task ATableInALaterRow_IsNotDrawnOverWhatFollows(string panelStyle, string itemStyle, double spacer, double rowHeight)
        {
            // An item past the first row starts below the row above it, not at the container's top.
            var rows = string.Concat(Enumerable.Range(1, 32).Select(i => $"<tr><td>w{i}_0</td><td>9.99</td></tr>"));
            var positions = await PaintedWords.PositionsAsync(
                "<!DOCTYPE html><html><head><style>@page { size: A4; margin: 10mm } body { margin: 0; font: 10pt/12pt sans-serif } " +
                $"td {{ height: {rowHeight}pt }} .panel > div {{ {itemStyle} }}</style></head><body><div style='height:{spacer}pt'></div>" +
                $"<div class='panel' style='{panelStyle}'>" +
                "<div><h1>w0_0</h1></div><div><p>w0_1</p></div>" +
                $"<div><table>{rows}</table></div><div>w998_0</div></div><div>w999_0</div></body></html>");

            var words = new[] { "w0_0" }.Concat(Enumerable.Range(1, 32).Select(i => $"w{i}_0")).Append("w999_0").ToList();
            Assert.True(positions["w999_0"].Page > 0, "fixture: the table has to split");
            for (var i = 1; i < words.Count; i++)
            {
                var (previous, next) = (positions[words[i - 1]], positions[words[i]]);
                Assert.True(next.Page > previous.Page || (next.Page == previous.Page && next.Y >= previous.Y + 10),
                    $"{words[i]} at page {next.Page} y {next.Y}, {words[i - 1]} at page {previous.Page} y {previous.Y}");
            }
        }
    }
}
