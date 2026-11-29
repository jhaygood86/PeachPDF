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
    [Fact]
    public async Task ScriptPlaceholders_AreAtTheDepthOfTheScripts_AndAScriptlevelChangeIsFromTheParent()
    {
        var log = await LogAsync("""
            <math><mmultiscripts id="m"><mi>x</mi><none id="n"/><mi>b</mi><mprescripts id="p"/><mi>c</mi><none/></mmultiscripts></math>
            """, """
            var depth = function (id) { return getComputedStyle(document.getElementById(id)).getPropertyValue('math-depth'); };
            var before = [depth('n'), depth('p')].join(',');
            document.getElementById('n').setAttribute('scriptlevel', '+1');
            Log.info(before + ' ' + depth('n'));
            """);

        Assert.Equal(["1,1 1"], log);
    }

    [Fact]
    public async Task OverflowResolvesToItsTwoAxes_AndDisplayTakesAMathInnerType()
    {
        var log = await LogAsync("""
            <div id="a" style="overflow: scroll"></div><div id="b" style="overflow: hidden auto"></div><div id="c" style="display: block math"></div><div id="d" style="display: inline math"></div>
            """, """
            var cs = function (id, p) { return getComputedStyle(document.getElementById(id)).getPropertyValue(p); };
            Log.info([cs('a', 'overflow'), cs('b', 'overflow'), cs('c', 'display'), cs('d', 'display')].join('|'));
            """);

        Assert.Equal(["scroll|hidden auto|block|inline-block"], log);
    }

    [Fact]
    public async Task AnInfixVerticalLineBetweenOperands_IsNotStretched_AndASlashHasMediumSpace()
    {
        var log = await LogAsync("""
            <math><mrow><mn id="a">1</mn><mo id="bar">|</mo><mn id="b">2</mn><mspace width="1em" height="3em" depth="3em"/></mrow></math>
            <math><mrow><mn id="c">1</mn><mo id="slash">/</mo><mn id="d">2</mn></mrow></math>
            """, """
            var box = function (id) { return document.getElementById(id).getBoundingClientRect(); };
            var barBox = box('bar'), slash = box('slash');
            Log.info([barBox.height < 20, Math.round((slash.left - box('c').right) * 100) / 100 > 0, Math.abs((box('d').left - slash.right) - (slash.left - box('c').right)) < 0.5].join(' '));
            """);

        Assert.Equal(["true true true"], log);
    }

    [Fact]
    public async Task AnInvalidScriptedElement_IsStillEmbellishedThroughItsFirstChild()
    {
        var log = await LogAsync("""
            <math><mn id="a">1</mn><munderover id="u"><mo lspace="2em" rspace="0em">x</mo><mn>2</mn></munderover></math>
            <math><mn id="b">1</mn><munderover id="v"><mn>x</mn><mo lspace="2em" rspace="0em">2</mo></munderover></math>
            """, """
            var box = function (id) { return document.getElementById(id).getBoundingClientRect(); };
            Log.info([box('u').left - box('a').right > 20, Math.abs(box('v').left - box('b').right) < 1].join(' '));
            """);

        Assert.Equal(["true true"], log);
    }

    [Fact]
    public async Task AnInlineBlockAloneOnItsLineAfterABreak_HasItsRectangle()
    {
        var log = await LogAsync("""
            <div style="margin:0"><span id="a" style="display:inline-block;width:50px;height:50px"></span><br><span id="b" style="display:inline-block;width:50px;height:50px"></span><div>x</div></div>
            """, """
            var box = function (id) { return document.getElementById(id).getBoundingClientRect(); };
            var a = box('a'), b = box('b');
            Log.info([b.left === a.left, b.top >= a.bottom, b.width, b.height].join(' '));
            """);

        Assert.Equal(["true true 50 50"], log);
    }

    [Fact]
    public async Task AnAccentCharacterOverAShortBase_IsSetAsAnAccent()
    {
        var log = await LogAsync("""
            <math><mover id="a"><mi>x</mi><mo>˘</mo></mover></math>
            <math><mover id="b" accent="true"><mi>x</mi><mo>˘</mo></mover></math>
            <math><mover id="c" accent="false"><mi>x</mi><mo>˘</mo></mover></math>
            """, """
            var box = function (id) { return document.getElementById(id).getBoundingClientRect(); };
            var a = box('a'), b = box('b'), c = box('c');
            Log.info([Math.abs(a.height - b.height) < 0.01, Math.abs(a.height - c.height) > 0.01].join(' '));
            """);

        Assert.Equal(["true true"], log);
    }

    [Fact]
    public async Task AStretchyOperatorInARightToLeftRadical_AndTheMirroredOperators_AreSetWithoutErrors()
    {
        var log = await LogAsync("""
            <math dir="rtl"><msqrt><mi>x</mi></msqrt><mrow><mo>(</mo><mi>y</mi><mo>)</mo></mrow></math>
            <math id="plain"><msqrt><mi>x</mi></msqrt></math>
            """, """
            Log.info(document.getElementById('plain').getBoundingClientRect().width > 0);
            """);

        Assert.Equal(["true"], log);
    }
}
