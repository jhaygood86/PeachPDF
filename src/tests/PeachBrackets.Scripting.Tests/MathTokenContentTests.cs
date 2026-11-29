using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>What a script reads of the elements a MathML token holds (MathML Core 3.2) and of the rectangles the layout reports.</summary>
public class MathTokenContentTests
{
    private static async Task<List<string>> LogAsync(string body, string script)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 600,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body + "<script>" + script + "</script>"), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return logger.Texts;
    }

    [Fact]
    public async Task AnElementInsideATokenIsWhereTheDocumentPutsIt_NotWhereItsOwnLayoutStarted()
    {
        var log = await LogAsync("""
            <div style="position:absolute;left:100px;top:100px"><math display="block" style="font-size:25px"><mrow><mi id="a" style="margin-left:30px">X</mi></mrow></math></div>
            <div style="position:absolute;left:400px;top:100px"><math display="block" style="font-size:25px"><mrow><mi id="b">X</mi></mrow></math></div>
            """, """
            var ns = 'http://www.w3.org/1998/Math/MathML';
            ['a', 'b'].forEach(function (id) {
              var token = document.getElementById(id), child = document.createElementNS(ns, 'mtext');
              child.textContent = 'a';
              token.appendChild(child);
              var t = token.getBoundingClientRect(), c = child.getBoundingClientRect();
              Log.info([id, Math.round(c.left - t.left), c.top >= t.top, c.left > 90].join(' '));
            });
            """);

        Assert.Equal(["a 0 true true", "b 0 true true"], log);
    }

    [Fact]
    public async Task ATokenMargin_MovesTheElementsInsideIt()
    {
        var log = await LogAsync("""
            <div style="position:absolute;left:100px;top:100px"><math display="block" style="font-size:25px"><mrow><mi id="a" style="margin-left:30px">X</mi></mrow></math></div>
            <div style="position:absolute;left:100px;top:300px"><math display="block" style="font-size:25px"><mrow><mi id="b">X</mi></mrow></math></div>
            """, """
            var ns = 'http://www.w3.org/1998/Math/MathML';
            var lefts = ['a', 'b'].map(function (id) {
              var token = document.getElementById(id), child = document.createElementNS(ns, 'mtext');
              child.textContent = 'a';
              token.appendChild(child);
              return child.getBoundingClientRect().left - token.parentNode.getBoundingClientRect().left;
            });
            Log.info(Math.round(lefts[0] - lefts[1]));
            """);

        Assert.Equal(["30"], log);
    }

    [Fact]
    public async Task CaretPositionFromPoint_NeedsItsTwoCoordinates_AndTakesADictionary()
    {
        var log = await LogAsync("<div id='t'>x</div>", """
            function name(f) { try { f(); return 'none'; } catch (e) { return e.name; } }
            Log.info([name(function () { document.caretPositionFromPoint(); }), name(function () { document.caretPositionFromPoint(5); }),
                      name(function () { document.caretPositionFromPoint(5, 5, 'foo'); }), name(function () { document.caretPositionFromPoint(5, 5, 6); })].join(' '));
            """);

        Assert.Equal(["TypeError TypeError TypeError TypeError"], log);
    }
}
