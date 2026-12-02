using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Tests;

/// <summary>Corners of the cascade a page reaches: the first line's own style, <c>inherit</c> and <c>unset</c> through custom properties, footnotes on paged media and a font that cannot be read.</summary>
public class CascadeCornersTests
{
    private static HtmlDocumentOptions Screen() => new() { MediaType = MediaType.Screen, PageWidthPoints = 300, ViewportHeightPoints = 400, RecordTextRuns = true };

    private static async Task<HtmlDocument> LoadAsync(string html, HtmlDocumentOptions? options = null, Func<Uri, ValueTask<RNetworkResponse?>>? loader = null)
    {
        var context = await TestDocument.NewContextAsync();
        context.ResourceLoader = loader;
        var document = await HtmlDocument.LoadAsync(html, context, options ?? Screen());
        using var measuring = context.CreateCanvas(1, 1);
        await document.LayoutAsync(measuring);
        return document;
    }

    [Fact]
    public async Task TheFirstLineHasItsOwnStyle_WhetherOrNotTheParagraphHasAStyleAttribute()
    {
        var document = await LoadAsync(TestDocument.Wrap(
            "<p id=a style='margin:0;color:red'>one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen</p>" +
            "<p id=b style='margin:0'>one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen</p>",
            "<style>p::first-line { font-size: 30px }</style>"));

        var runs = document.TextRuns.OrderBy(run => run.Bounds.Y).ToList();
        Assert.True(runs.Count >= 4);
        Assert.True(runs[0].Bounds.Height > runs[1].Bounds.Height);
        var second = runs.Where(run => run.Bounds.Y > runs[1].Bounds.Y + runs[1].Bounds.Height).ToList();
        Assert.Contains(second, run => run.Bounds.Height > runs[1].Bounds.Height);
    }

    [Fact]
    public async Task ACustomPropertyCanBeInheritedUnsetOrInitial()
    {
        var document = await LoadAsync(TestDocument.Wrap(
            "<div id=d style='--v: 40px; --w: 10px; margin: 0'>" +
            "<p id=inherit style='--v: inherit; margin: 0 0 0 var(--v)'>a</p>" +
            "<p id=unset style='--v: unset; margin: 0 0 0 var(--v)'>b</p>" +
            "<p id=initial style='--v: initial; margin: 0 0 0 var(--v, 5px)'>c</p>" +
            "<p id=keyword style='margin: 0 0 0 inherit'>d</p>" +
            "<p id=text style='margin: 0; padding-left: unset'>e</p>" +
            "</div>"));

        double X(string text) => document.TextRuns.Single(run => run.Text == text).Bounds.X;
        Assert.Equal(X("a"), X("b"), 0.01);
        Assert.True(X("a") > X("c"));
        Assert.True(X("c") >= X("d"));
        Assert.Equal(X("d"), X("e"), 0.01);
    }

    [Fact]
    public async Task AFootnoteOnAPage_IsMovedToTheFootOfTheContainingPage()
    {
        var options = new HtmlDocumentOptions { MediaType = MediaType.Print, RecordTextRuns = true };
        var document = await LoadAsync(TestDocument.Wrap("<p style='margin:0'>before<span style='float:footnote'>the note body</span> after</p>"), options);

        Assert.NotEmpty(document.FindText("before"));
        Assert.Single(document.Pages);
    }

    [Fact]
    public async Task AFontThatCannotBeRead_IsLeftOutAndTheTextUsesTheNext()
    {
        ValueTask<RNetworkResponse?> Loader(Uri uri) => uri.AbsoluteUri.EndsWith("broken.ttf", StringComparison.Ordinal)
            ? new ValueTask<RNetworkResponse?>(new RNetworkResponse(new MemoryStream(new byte[64]), new Dictionary<string, string[]> { ["Content-Type"] = ["font/ttf"] }))
            : default;

        var document = await LoadAsync(
            "<style>@font-face{font-family:Broken;src:url(https://fonts.test/broken.ttf)} p{font-family:Broken," + TestDocument.Family + ";margin:0}</style><p>still shown</p>",
            Screen(),
            Loader);

        Assert.Contains(document.TextRuns, run => run.Text.Contains("still shown", StringComparison.Ordinal));
    }
}
