using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>A script that scrolls the page (<c>window.scrollTo</c>, <c>scrollBy</c>) tells the host where to: the page is scrolled by the host, not by the document.</summary>
public class WindowScrollTests
{
    private static async Task<(HtmlDocument Document, CollectingLogger Logger)> RunAsync(string script)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ViewportHeightPoints = 200,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap($"<div style='height: 2000px'></div><script>{script}</script>"), context, options);
        using var measuring = context.CreateCanvas(1, 1);
        await document.LayoutAsync(measuring);
        return (document, logger);
    }

    [Fact]
    public async Task NothingIsRequestedUntilAScriptScrolls()
    {
        var (document, _) = await RunAsync("");

        Assert.Null(document.RequestedScroll);
    }

    [Fact]
    public async Task ScrollToAsksForThatCorner_InPoints()
    {
        var (document, _) = await RunAsync("window.scrollTo(40, 80)");

        Assert.Equal((30.0, 60.0), document.RequestedScroll);
    }

    [Fact]
    public async Task ScrollToTakesAnOptionsObject_AndLeavesAnAxisItDoesNotNameWhereItWas()
    {
        var (document, _) = await RunAsync("window.scrollTo(40, 80); window.scrollTo({ top: 120 })");

        Assert.Equal((30.0, 90.0), document.RequestedScroll);
    }

    [Fact]
    public async Task ScrollByAddsToWhereThePageWasScrolledTo_AndScrollXAndYReadItBack()
    {
        var (document, logger) = await RunAsync("window.scrollTo(10, 20); window.scrollBy(5, 6); console.log(scrollX + ',' + scrollY + ',' + pageXOffset + ',' + pageYOffset)");

        Assert.Equal((11.25, 19.5), document.RequestedScroll);
        Assert.Contains("15,26,15,26", logger.Messages.Single());
    }
}
