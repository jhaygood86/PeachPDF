using PeachBrackets.Html;
using PeachBrackets.Html.Fragments;
using PeachPDF.Tests.TestSupport;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace PeachBrackets.Engine.Tests.Integration
{
    /// <summary>
    /// A first body row that does not fit below its table's head on the page the table starts on moves to
    /// the next page together with the caption and the header
    /// (<see href="https://www.w3.org/TR/css-tables-3/#breaking-rules">css-tables-3 §6.1</see>), whatever
    /// makes it taller than the one line of text the engine's pre-check estimates (issue #2610).
    /// </summary>
    public class TableFirstRowPageEdgeTests
    {
        // A 240 x 300pt sheet with 20pt margins: a band 260pt tall.
        private const double PageWidth = 240;
        private const double PageHeight = 300;
        private const double Margin = 20;
        private const double Band = PageHeight - 2 * Margin;

        private const string Header = "<thead><tr><th>HEADWORD</th></tr></thead>";

        private const string Style =
            "<style>body{font:10pt/1.2 sans-serif}table{width:100%;border-spacing:0}th,td{padding:0}"
            + "th{height:20pt}td{vertical-align:bottom;border-bottom:1pt solid}tr{break-inside:avoid}</style>";

        /// <summary>A first row one line tall in text and 32pt in its declared height.</summary>
        private const string Tall = "<tr><td style='height:32pt'>FIRSTWORD</td></tr>";

        /// <summary>A first row three lines tall in its text alone.</summary>
        private const string Wrapped = "<tr><td>FIRSTWORD<br>FIRSTWORD<br>LASTWORD</td></tr>";

        private static string Document(double spacer, string firstRow, string head = Header, int rows = 24,
            string extra = "", string before = "", string tableStyle = "") =>
            LayoutHarness.Wrap(
                Style + extra + $"<div style='height:{spacer}pt'>x</div>" + before
                + $"<table style='{tableStyle}'>{head}<tbody>{firstRow}"
                + string.Concat(Enumerable.Range(2, rows - 1).Select(i => $"<tr><td style='height:32pt'>ROWWORD</td></tr>"))
                + "</tbody></table>");

        private static async Task<HtmlContainerInt> LayoutAsync(string html)
        {
            var (_, container) = await LayoutHarness.LayoutAsync(
                html, pageWidth: PageWidth, pageHeight: PageHeight, margin: Margin);
            return container;
        }

        public static IEnumerable<object[]> Spacers() =>
            Enumerable.Range(0, 8).Select(i => new object[] { 200d + i * 4 });

        [Theory]
        [MemberData(nameof(Spacers))]
        public async Task ARowWithADeclaredHeight_StaysWholeUnderItsHeader(double spacer)
        {
            var container = await LayoutAsync(Document(spacer, Tall));

            // 20pt of header and 33pt of row.
            AssertFirstRowUnderHeader(container, expectedPage: spacer + 53 <= Band ? 0 : 1);
        }

        [Theory]
        [MemberData(nameof(Spacers))]
        public async Task ARowOfWrappedText_StaysWholeUnderItsHeader(double spacer)
        {
            var container = await LayoutAsync(Document(spacer, Wrapped));

            var page = SinglePageOf(container, "FIRSTWORD");
            Assert.Equal(page, SinglePageOf(container, "LASTWORD"));
            AssertHeadersFollowTheRows(container);
        }

        [Fact]
        public async Task AHeaderlessTableTallerThanAPage_MovesItsFirstRowWhole()
        {
            var container = await LayoutAsync(Document(232, Tall, head: ""));

            Assert.Equal(1, SinglePageOf(container, "FIRSTWORD"));
            Assert.Equal(0, CountPerPage(container, "ROWWORD")[0]);
        }

        [Fact]
        public async Task ACaptionMovesWithTheFirstRow()
        {
            var container = await LayoutAsync(Document(204, Tall, head: "<caption>CAPWORD</caption>" + Header));

            Assert.Equal(1, SinglePageOf(container, "CAPWORD"));
            AssertFirstRowUnderHeader(container, expectedPage: 1);
        }

        /// <summary>The same move made by the pre-check, from its one-line estimate, takes the caption too.</summary>
        [Fact]
        public async Task ACaptionIsNotLeftBehindWhenTheEstimateAlreadyMovesTheTable()
        {
            var container = await LayoutAsync(Document(
                224, "<tr><td>FIRSTWORD</td></tr>", head: "<caption>CAPWORD</caption>" + Header));

            Assert.Equal(1, SinglePageOf(container, "CAPWORD"));
            AssertFirstRowUnderHeader(container, expectedPage: 1);
        }

        [Fact]
        public async Task AHeadingThatAvoidsABreakAfterItMovesWithTheTable()
        {
            var container = await LayoutAsync(Document(200, Tall,
                before: "<p style='margin:0;break-after:avoid'>HEADING</p>"));

            Assert.Equal(1, SinglePageOf(container, "HEADING"));
            AssertFirstRowUnderHeader(container, expectedPage: 1);
        }

        [Theory]
        [InlineData(200)]
        [InlineData(204)]
        [InlineData(212)]
        public async Task ARepeatingFooterClosesEveryPageAfterTheMove(double spacer)
        {
            var container = await LayoutAsync(Document(
                spacer, Tall, head: Header + "<tfoot><tr><td>FOOTWORD</td></tr></tfoot>"));

            AssertFirstRowUnderHeader(container, expectedPage: 1);
            Assert.Equal(CountPerPage(container, "HEADWORD"), CountPerPage(container, "FOOTWORD"));
        }

        [Theory]
        [InlineData("<tr><td style='height:400pt'>FIRSTWORD</td></tr>")]
        [InlineData("<tr><td style='height:250pt'>FIRSTWORD</td></tr>")]
        public async Task ARowNoPageHoldsUnderTheHeader_IsNotMovedRepeatedly(string firstRow)
        {
            var container = await LayoutAsync(Document(100, firstRow));

            Assert.Equal(0, SinglePageOf(container, "FIRSTWORD"));
        }

        /// <summary>
        /// With nothing above the table but the body's margin, moving it would leave the first page blank
        /// (<see href="https://www.w3.org/TR/css-break-3/#unforced-breaks">css-break-3 §4.4</see>).
        /// </summary>
        [Theory]
        [InlineData(1, 40)]
        [InlineData(236, 1)]
        public async Task ATableAtTheTopOfItsPage_IsNotMovedOffIt(double height, int lines)
        {
            var text = string.Join("<br>", Enumerable.Repeat("FIRSTWORD", lines));
            var container = await LayoutAsync(LayoutHarness.Wrap(
                Style + $"<div style='margin-top:6pt'><table>{Header}<tbody>"
                + $"<tr><td style='height:{height}pt'>{text}</td></tr></tbody></table></div>"));

            Assert.True(CountPerPage(container, "FIRSTWORD")[0] > 0, "the first page was left blank");
        }

        [Fact]
        public async Task ANestedTableMovesItsFirstRowAndHeaderTogether()
        {
            var container = await LayoutAsync(LayoutHarness.Wrap(
                Style + "<div style='height:200pt'>x</div>"
                + $"<table><tbody><tr style='break-inside:auto'><td><table>{Header}<tbody>{Tall}</tbody></table></td></tr></tbody></table>"));

            Assert.Equal(SinglePageOf(container, "HEADWORD"), SinglePageOf(container, "FIRSTWORD"));
        }

        [Fact]
        public async Task LayingTheDocumentOutAgain_GivesTheSamePages()
        {
            var passes = await LayoutHarness.LayoutRepeatedlyAsync(
                Document(216, Tall), passes: 2,
                (_, container) => string.Join(",", CountPerPage(container, "HEADWORD")) + "|"
                                  + string.Join(",", CountPerPage(container, "FIRSTWORD")),
                pageWidth: PageWidth, pageHeight: PageHeight, margin: Margin);

            Assert.Equal(passes[0], passes[1]);
        }

        private static void AssertFirstRowUnderHeader(HtmlContainerInt container, int expectedPage)
        {
            Assert.Equal(expectedPage, SinglePageOf(container, "FIRSTWORD"));
            Assert.Equal(1, CountPerPage(container, "HEADWORD")[expectedPage]);
            AssertHeadersFollowTheRows(container);
        }

        /// <summary>Exactly one header on each page a body row reaches, and none elsewhere (§6.2).</summary>
        private static void AssertHeadersFollowTheRows(HtmlContainerInt container)
        {
            var headers = CountPerPage(container, "HEADWORD");
            var first = CountPerPage(container, "FIRSTWORD");
            var others = CountPerPage(container, "ROWWORD");

            Assert.True(headers.Count > 1, "fixture does not paginate, so it asserts nothing");
            Assert.Equal(others.Select((n, i) => n + first[i] > 0 ? 1 : 0), headers);
        }

        private static int SinglePageOf(HtmlContainerInt container, string word)
        {
            var counts = CountPerPage(container, word);
            return Assert.Single(Enumerable.Range(0, counts.Count), i => counts[i] > 0);
        }

        private static List<int> CountPerPage(HtmlContainerInt container, string word) =>
            [.. container.FragmentTree!.Fragmentainers
                .OrderBy(f => f.SlotIndex)
                .Select(f => Flatten(f.Root)
                    .SelectMany(b => b.Words)
                    .Count(w => w.Word.Text == word))];

        private static IEnumerable<BoxFragment> Flatten(BoxFragment fragment)
        {
            yield return fragment;

            foreach (var child in fragment.Children)
            {
                foreach (var descendant in Flatten(child)) yield return descendant;
            }
        }
    }
}
