using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>
/// A page its scripts changed is styled and laid out from the tree they left, not from that tree written out as markup and parsed again: what a
/// script made is in the document as it made it, and the copy the pipeline works on keeps the elements' places in document order.
/// </summary>
public class ScriptedTreeTests
{
    private static async Task<(HtmlDocument Document, CollectingLogger Logger)> LoadAsync(string body, bool keepAlive = false)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 400,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body), context, options);
        using var measuring = context.CreateCanvas(1, 1);
        await document.LayoutAsync(measuring);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return (document, logger);
    }

    [Fact]
    public async Task AnElementAScriptMade_IsInTheLoadedDocument()
    {
        var (document, _) = await LoadAsync("<div id='host'></div><script>var d = document.createElement('p'); d.id = 'made'; d.textContent = 'x'; document.getElementById('host').appendChild(d);</script>");
        using (document)
        {
            Assert.NotNull(document.GetElement("made"));
        }
    }

    [Fact]
    public async Task AdjacentTextNodes_LayOutAsOneRun_AndComments_AreNotRendered()
    {
        // The span with split text and a comment in it measures as the one with the same text whole, in the script's own layout read and in the document.
        var (document, logger) = await LoadAsync("""
            <span id='whole'>hello world</span><br><span id='split'></span>
            <script>
            var s = document.getElementById('split');
            s.appendChild(document.createTextNode('hello'));
            s.appendChild(document.createComment('not shown'));
            s.appendChild(document.createTextNode(' world'));
            var a = document.getElementById('whole').getBoundingClientRect();
            var b = s.getBoundingClientRect();
            Log.info(a.width === b.width && a.width > 0);
            </script>
            """);
        using (document)
        {
            Assert.Equal(["true"], logger.Texts);
            Assert.NotNull(document.GetElement("split"));
        }
    }

    [Fact]
    public async Task ChangesToThePage_ReachALaterLoad_OfAKeptDocument()
    {
        // The container-query pass and a restyle load the document again; each starts from what the scripts left, not from the page as it was written.
        var (document, logger) = await LoadAsync("""
            <div id='host'></div>
            <style>@container (min-width: 1px) { #made { color: red } } #host { container-type: inline-size }</style>
            <script>
            var d = document.createElement('p'); d.id = 'made'; d.textContent = 'x';
            document.getElementById('host').appendChild(d);
            Log.info(document.querySelectorAll('#host > p').length);
            </script>
            """);
        using (document)
        {
            Assert.Equal(["1"], logger.Texts);
            Assert.NotNull(document.GetElement("made"));
        }
    }

    [Fact]
    public async Task MathMLElementsAScriptAppended_AreForeignContentWhereTheyAreFinallyPut()
    {
        // An element made on its own and appended later is MathML only because of where it ends up, as when markup is parsed: maction shows only its first child.
        var scripted = await LoadAsync("""
            <math><maction id='m'></maction></math>
            <script>
            var m = document.getElementById('m');
            for (var t of ['X', 'p', 'E']) { var mn = document.createElementNS('http://www.w3.org/1998/Math/MathML', 'mn'); mn.textContent = t; m.appendChild(mn); }
            </script>
            """);
        var written = await LoadAsync("<math><maction id='m'><mn>X</mn><mn>p</mn><mn>E</mn></maction></math>");
        using (scripted.Document)
        using (written.Document)
        {
            var context = await TestDocument.NewContextAsync();
            var a = await TestDocument.PaintAsync(context, scripted.Document);
            var b = await TestDocument.PaintAsync(context, written.Document);
            Assert.True(a.ToPixelBuffer().PremultipliedRgba.Span.SequenceEqual(b.ToPixelBuffer().PremultipliedRgba.Span));
        }
    }
}
