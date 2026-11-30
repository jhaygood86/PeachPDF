namespace PeachBrackets.Scripting.Tests;

/// <summary>What a script gets from <c>querySelector</c>, <c>querySelectorAll</c>, <c>matches</c> and <c>closest</c>: the elements, in document order, wherever layout put them in the box tree.</summary>
public class QuerySelectorTests
{
    // Runs the script in a document and returns what it logged; a script error fails the test.
    private static async Task<List<string>> LogAsync(string script, string body = "")
    {
        var logger = new CollectingLogger();
        var host = new JintScriptHost(new JintScriptOptions { Logger = logger });
        var context = await TestDocument.NewContextAsync();
        using var document = await HtmlDocument.LoadAsync(
            TestDocument.Wrap(body + "<script>" + script + "</script>"),
            context,
            new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400, ScriptHost = host, MeasuringCanvasFactory = () => context.CreateCanvas(1, 1) });
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return logger.Texts;
    }

    private const string ids = "function ids(list) { return Array.prototype.map.call(list, function (e) { return e.id; }).join(); }";

    [Fact]
    public async Task ElementsInDocumentOrder_AndTheScopeIsNotOneOfThem()
    {
        var log = await LogAsync(ids + """
            var a = document.getElementById('a');
            console.log(ids(document.querySelectorAll('p')));
            console.log(ids(a.querySelectorAll('*')));
            console.log(ids(a.querySelectorAll('div p, section')));
            console.log(a.querySelector('p').id + ',' + a.querySelector('table'));
            """, "<div id='a'><p id='b'>1</p><section id='c'><p id='d'>2</p></section></div><div id='e'><p id='f'>3</p></div>");

        Assert.Equal(["b,d,f", "b,c,d", "b,c,d", "b,null"], log);
    }

    [Fact]
    public async Task ScopeIsTheElementTheQueryWasMadeOn()
    {
        var log = await LogAsync(ids + """
            var a = document.getElementById('a');
            console.log(ids(a.querySelectorAll(':scope > *')));
            console.log(ids(a.querySelectorAll(':scope p')));
            console.log(a.matches(':scope.x') + ',' + document.getElementById('e').matches(':scope.x'));
            console.log(document.getElementById('d').closest(':scope').id);
            """, "<div id='a' class='x'><p id='b'>1</p><section id='c'><p id='d'>2</p></section></div><div id='e'><p id='f'>3</p></div>");

        Assert.Equal(["b,c", "b,d", "true,false", "d"], log);
    }

    [Fact]
    public async Task AnElementLayoutWrappedInAnAnonymousBox_IsFound()
    {
        // Inline content beside a block is wrapped by layout; a query used to stop at the wrapper and miss what was inside it.
        var log = await LogAsync(ids + """
            var w = document.getElementById('w');
            console.log(ids(w.querySelectorAll('b, i, p')));
            console.log(ids(w.querySelectorAll('#w > *')));
            console.log(w.querySelector('i').id);
            """, "<div id='w'>text <b id='b'>b</b> <i id='i'>i</i><p id='p'>block</p>tail <u id='u'>u</u></div>");

        Assert.Equal(["b,i,p", "b,i,p,u", "i"], log);
    }

    [Fact]
    public async Task APseudoElementSelector_MatchesNothing()
    {
        var log = await LogAsync(ids + """
            console.log(document.querySelectorAll('p::before').length + ',' + document.querySelectorAll('::after').length);
            console.log(document.getElementById('b').matches('p::before'));
            console.log(ids(document.querySelectorAll('p::before, p')));
            """, "<p id='b'>1</p>");

        Assert.Equal(["0,0", "false", "b"], log);
    }

    [Fact]
    public async Task AnInvalidSelector_IsASyntaxError()
    {
        var log = await LogAsync("""
            ['p >>', 'p[', 'p:not('].forEach(function (s) {
                try { document.querySelector(s); console.log('no error'); } catch (e) { console.log(e.name); }
            });
            """, "<p>1</p>");

        Assert.Equal(["SyntaxError", "SyntaxError", "SyntaxError"], log);
    }

    [Fact]
    public async Task AnInlineMathTree_IsFoundLikeAnyOther_AndDoesNotBreakAQuery()
    {
        // A script holds boxes: the elements of inline MathML are boxes while it runs (it materializes them), and are found like any others.
        var log = await LogAsync(ids + """
            console.log(ids(document.querySelectorAll('p, b, mi, mo')));
            console.log(document.querySelectorAll('*').length > 3);
            console.log(document.querySelector('math') !== null);
            console.log(document.querySelector(':is(mi, b)').id);
            console.log(document.getElementById('m').querySelectorAll('*').length);
            """, "<p id='p'>text <math id='m'><mrow><mi id='x'>x</mi><mo id='o'>+</mo><mn>1</mn></mrow></math> <b id='b'>b</b></p>");

        Assert.Equal(["p,x,o,b", "true", "true", "x", "4"], log);
    }
}
