namespace PeachBrackets.Tests;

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
        "<style>body{font-size:10pt;line-height:1.2}table{width:100%;border-spacing:0}th,td{padding:0}"
        + "th{height:20pt}td{vertical-align:bottom;border-bottom:1pt solid}tr{break-inside:avoid}</style>";

    /// <summary>A first row one line tall in text and 32pt in its declared height.</summary>
    private const string Tall = "<tr><td style='height:32pt'>FIRSTWORD</td></tr>";

    /// <summary>A first row three lines tall in its text alone.</summary>
    private const string Wrapped = "<tr><td>FIRSTWORD<br>FIRSTWORD<br>LASTWORD</td></tr>";

    private static string Document(double spacer, string firstRow, string head = Header, int rows = 24,
        string extra = "", string before = "", string tableStyle = "") =>
        TestDocument.Wrap(
            Style + extra + $"<div style='height:{spacer}pt'>x</div>" + before
            + $"<table style='{tableStyle}'>{head}<tbody>{firstRow}"
            + string.Concat(Enumerable.Range(2, rows - 1).Select(i => $"<tr><td style='height:32pt'>ROWWORD</td></tr>"))
            + "</tbody></table>");

    private static async Task<HtmlDocument> LayoutAsync(string html)
    {
        var options = new HtmlDocumentOptions { PageWidthPoints = PageWidth, PageHeightPoints = PageHeight, RecordTextRuns = true };
        options.SetMargins(Margin);
        var (_, document) = await TestDocument.LoadAsync(html, options);
        return document;
    }

    public static IEnumerable<object[]> Spacers() =>
        Enumerable.Range(0, 8).Select(i => new object[] { 200d + i * 4 });

    [Theory]
    [MemberData(nameof(Spacers))]
    public async Task ARowWithADeclaredHeight_StaysWholeUnderItsHeader(double spacer)
    {
        var document = await LayoutAsync(Document(spacer, Tall));

        // 20pt of header and 33pt of row.
        AssertFirstRowUnderHeader(document, expectedPage: spacer + 53 <= Band ? 0 : 1);
    }

    [Theory]
    [MemberData(nameof(Spacers))]
    public async Task ARowOfWrappedText_StaysWholeUnderItsHeader(double spacer)
    {
        var document = await LayoutAsync(Document(spacer, Wrapped));

        var page = SinglePageOf(document, "FIRSTWORD");
        Assert.Equal(page, SinglePageOf(document, "LASTWORD"));
        AssertHeadersFollowTheRows(document);
    }

    [Fact]
    public async Task AHeaderlessTableTallerThanAPage_MovesItsFirstRowWhole()
    {
        var document = await LayoutAsync(Document(232, Tall, head: ""));

        Assert.Equal(1, SinglePageOf(document, "FIRSTWORD"));
        Assert.Equal(0, CountPerPage(document, "ROWWORD")[0]);
    }

    [Fact]
    public async Task ACaptionMovesWithTheFirstRow()
    {
        var document = await LayoutAsync(Document(204, Tall, head: "<caption>CAPWORD</caption>" + Header));

        Assert.Equal(1, SinglePageOf(document, "CAPWORD"));
        AssertFirstRowUnderHeader(document, expectedPage: 1);
    }

    /// <summary>The same move made by the pre-check, from its one-line estimate, takes the caption too.</summary>
    [Fact]
    public async Task ACaptionIsNotLeftBehindWhenTheEstimateAlreadyMovesTheTable()
    {
        var document = await LayoutAsync(Document(
            224, "<tr><td>FIRSTWORD</td></tr>", head: "<caption>CAPWORD</caption>" + Header));

        Assert.Equal(1, SinglePageOf(document, "CAPWORD"));
        AssertFirstRowUnderHeader(document, expectedPage: 1);
    }

    [Fact]
    public async Task AHeadingThatAvoidsABreakAfterItMovesWithTheTable()
    {
        var document = await LayoutAsync(Document(200, Tall,
            before: "<p style='margin:0;break-after:avoid'>HEADING</p>"));

        Assert.Equal(1, SinglePageOf(document, "HEADING"));
        AssertFirstRowUnderHeader(document, expectedPage: 1);
    }

    [Theory]
    [InlineData(200)]
    [InlineData(204)]
    [InlineData(212)]
    public async Task ARepeatingFooterClosesEveryPageAfterTheMove(double spacer)
    {
        var document = await LayoutAsync(Document(
            spacer, Tall, head: Header + "<tfoot><tr><td>FOOTWORD</td></tr></tfoot>"));

        AssertFirstRowUnderHeader(document, expectedPage: 1);
        Assert.Equal(CountPerPage(document, "HEADWORD"), CountPerPage(document, "FOOTWORD"));
    }

    [Theory]
    [InlineData("<tr><td style='height:400pt'>FIRSTWORD</td></tr>")]
    [InlineData("<tr><td style='height:250pt'>FIRSTWORD</td></tr>")]
    public async Task ARowNoPageHoldsUnderTheHeader_IsNotMovedRepeatedly(string firstRow)
    {
        var document = await LayoutAsync(Document(100, firstRow));

        Assert.Equal(0, SinglePageOf(document, "FIRSTWORD"));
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
        var document = await LayoutAsync(TestDocument.Wrap(
            Style + $"<div style='margin-top:6pt'><table>{Header}<tbody>"
            + $"<tr><td style='height:{height}pt'>{text}</td></tr></tbody></table></div>"));

        Assert.True(CountPerPage(document, "FIRSTWORD")[0] > 0, "the first page was left blank");
    }

    [Fact]
    public async Task ANestedTableMovesItsFirstRowAndHeaderTogether()
    {
        var document = await LayoutAsync(TestDocument.Wrap(
            Style + "<div style='height:200pt'>x</div>"
            + $"<table><tbody><tr style='break-inside:auto'><td><table>{Header}<tbody>{Tall}</tbody></table></td></tr></tbody></table>"));

        Assert.Equal(SinglePageOf(document, "HEADWORD"), SinglePageOf(document, "FIRSTWORD"));
    }

    private static void AssertFirstRowUnderHeader(HtmlDocument document, int expectedPage)
    {
        Assert.Equal(expectedPage, SinglePageOf(document, "FIRSTWORD"));
        Assert.Equal(1, CountPerPage(document, "HEADWORD")[expectedPage]);
        AssertHeadersFollowTheRows(document);
    }

    /// <summary>Exactly one header on each page a body row reaches, and none elsewhere (§6.2).</summary>
    private static void AssertHeadersFollowTheRows(HtmlDocument document)
    {
        var headers = CountPerPage(document, "HEADWORD");
        var first = CountPerPage(document, "FIRSTWORD");
        var others = CountPerPage(document, "ROWWORD");

        Assert.True(headers.Count > 1, "fixture does not paginate, so it asserts nothing");
        Assert.Equal(others.Select((n, i) => n + first[i] > 0 ? 1 : 0), headers);
    }

    private static int SinglePageOf(HtmlDocument document, string word)
    {
        var counts = CountPerPage(document, word);
        return Assert.Single(Enumerable.Range(0, counts.Count), i => counts[i] > 0);
    }

    private static List<int> CountPerPage(HtmlDocument document, string word) =>
        [.. Enumerable.Range(0, document.Pages.Count)
            .Select(page => document.GetTextRuns(page).Count(run => run.Text.Contains(word, StringComparison.Ordinal)))];
}
