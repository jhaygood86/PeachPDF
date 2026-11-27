using PeachBrackets.ScriptHosting;
using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Scripting.Tests;

/// <summary>
/// What a screen host gets from <see cref="HtmlDocument.DispatchScriptInputAsync"/>: its clicks and keys reach the scripts as events, a click on a link that no script
/// cancelled is followed, the document is loaded again when a script changed it, and the element a script focused has the document's focus.
/// </summary>
public class ScreenInputTests
{
    private static async Task<(HtmlDocument Document, RasterRenderContext Context, CollectingLogger Logger)> LoadAsync(string body, List<ScriptNavigation>? navigations = null)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 400,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger, KeepAliveForInput = true }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body), context, options);
        using var canvas = context.CreateCanvas(1, 1);
        await document.LayoutAsync(canvas);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return (document, context, logger);
    }

    [Fact]
    public async Task AClickReachesTheScriptsAsAnEvent_AndAScriptAddressRuns()
    {
        var (document, context, logger) = await LoadAsync("""
            <a id="go" href="javascript:Log.info('followed')">go</a>
            <script>document.getElementById('go').addEventListener('click', function (e) { Log.info('click ' + e.isTrusted + ' ' + e.button); });</script>
            """);
        using var _ = document;
        using var canvas = context.CreateCanvas(1, 1);

        var result = await document.DispatchScriptInputAsync(document.GetElement("go"), new ScriptInput("click"), canvas);

        Assert.True(result.DefaultAllowed);
        Assert.Equal(["click true 0", "followed"], logger.Texts);
    }

    [Fact]
    public async Task AClickOnALink_NoScriptCancelled_AsksTheHostToGoThere()
    {
        var (document, context, _) = await LoadAsync("""<a id="go" href="next.html?x=1" target="other" rel="noopener">go</a>""");
        using var _ = document;
        using var canvas = context.CreateCanvas(1, 1);

        var result = await document.DispatchScriptInputAsync(document.GetElement("go"), new ScriptInput("click"), canvas);

        var navigation = Assert.Single(result.Navigations);
        Assert.EndsWith("next.html?x=1", navigation.Url);
        Assert.Equal("other", navigation.Target);
        Assert.Equal("noopener", navigation.Rel);
    }

    [Fact]
    public async Task ACancelledClick_FollowsNothing_AndSaysSo()
    {
        var (document, context, _) = await LoadAsync("""
            <a id="go" href="next.html">go</a>
            <script>document.getElementById('go').addEventListener('click', function (e) { e.preventDefault(); });</script>
            """);
        using var _ = document;
        using var canvas = context.CreateCanvas(1, 1);

        var result = await document.DispatchScriptInputAsync(document.GetElement("go"), new ScriptInput("click"), canvas);

        Assert.False(result.DefaultAllowed);
        Assert.Empty(result.Navigations);
    }

    [Fact]
    public async Task EnterOnALink_IsAClick()
    {
        var (document, context, logger) = await LoadAsync("""
            <a id="go" href="javascript:Log.info('followed')">go</a>
            <script>document.getElementById('go').addEventListener('keydown', function (e) { Log.info('key ' + e.key + ' ' + e.keyCode); });</script>
            """);
        using var _ = document;
        using var canvas = context.CreateCanvas(1, 1);

        await document.DispatchScriptInputAsync(document.GetElement("go"), new ScriptInput("keydown", Key: "Enter", Code: "Enter", KeyCode: 13), canvas);

        Assert.Equal(["key Enter 13", "followed"], logger.Texts);
    }

    [Fact]
    public async Task WhenAScriptChangesTheDocument_ItIsLoadedAgain()
    {
        var (document, context, _) = await LoadAsync("""
            <p id="p">before</p><button id="b">go</button>
            <script>document.getElementById('b').addEventListener('click', function () { document.getElementById('p').textContent = 'after'; });</script>
            """);
        using var _ = document;
        using var canvas = context.CreateCanvas(1, 1);

        var result = await document.DispatchScriptInputAsync(document.GetElement("b"), new ScriptInput("click"), canvas);

        Assert.True(result.DocumentChanged);
        Assert.Contains(document.GetAccessibilityTree().Nodes, n => n.Text.Contains("after") || n.Name.Contains("after"));
    }

    [Fact]
    public async Task TheElementAScriptFocused_HasTheDocumentsFocus()
    {
        var (document, context, _) = await LoadAsync("""
            <input id="a"><button id="b" tabindex="0">go</button>
            <script>document.getElementById('b').addEventListener('click', function () { document.getElementById('a').focus(); });</script>
            """);
        using var _ = document;
        using var canvas = context.CreateCanvas(1, 1);

        await document.DispatchScriptInputAsync(document.GetElement("b"), new ScriptInput("click"), canvas);

        Assert.Equal("a", document.FocusedNode?.ElementId);
    }
    [Fact]
    public async Task TestRendered_IsAnEventOfTheWindow_AndWhatItChangesIsLoadedAgain()
    {
        var (document, context, _) = await LoadAsync("""
            <p id="p">before</p>
            <script>window.addEventListener('TestRendered', function () { document.getElementById('p').textContent = 'after'; });</script>
            """);
        using var _ = document;
        using var canvas = context.CreateCanvas(1, 1);

        var result = await document.DispatchScriptInputAsync(null, new ScriptInput("TestRendered"), canvas);

        Assert.True(result.DocumentChanged);
        Assert.Contains(document.GetAccessibilityTree().Nodes, n => n.Text.Contains("after") || n.Name.Contains("after"));
    }

    [Fact]
    public async Task TheScriptsOfAnXmlDocument_Run_AndWhatTheyLeaveIsTheDocument()
    {
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 400,
            Syntax = DocumentSyntax.Xml,
            ScriptHost = new JintScriptHost(new JintScriptOptions()),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        using var document = await HtmlDocument.LoadAsync("""
            <html xmlns="http://www.w3.org/1999/xhtml"><body><p id="p">before</p><script>document.getElementById('p').textContent = 'after';</script></body></html>
            """, context, options);
        using var canvas = context.CreateCanvas(1, 1);
        await document.LayoutAsync(canvas);

        Assert.Contains(document.GetAccessibilityTree().Nodes, n => n.Text.Contains("after") || n.Name.Contains("after"));
    }

    [Fact]
    public async Task TestRendered_ReachesTheRootElement_OfAnXmlDocument_AndTheElementsItAddsAreInIt()
    {
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 400,
            Syntax = DocumentSyntax.Xml,
            ScriptHost = new JintScriptHost(new JintScriptOptions { KeepAliveForInput = true }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        using var document = await HtmlDocument.LoadAsync("""
            <html xmlns="http://www.w3.org/1999/xhtml"><head><script>
            document.documentElement.addEventListener('TestRendered', function () {
              document.getElementById('a').appendChild(document.createTextNode('filled'));
              var b = document.createElementNS('http://www.w3.org/1999/xhtml', 'b');
              b.appendChild(document.createTextNode('added'));
              document.getElementById('host').appendChild(b);
            });
            </script></head><body><p id="a"></p><div id="host"></div></body></html>
            """, context, options);
        using var canvas = context.CreateCanvas(1, 1);
        await document.LayoutAsync(canvas);

        var result = await document.DispatchScriptInputAsync(null, new ScriptInput("TestRendered"), canvas);

        Assert.True(result.DocumentChanged);
        var texts = document.GetAccessibilityTree().Nodes.Select(n => n.Text + n.Name).ToList();
        Assert.Contains(texts, t => t.Contains("filled"));
        Assert.Contains(texts, t => t.Contains("added"));
    }
}
