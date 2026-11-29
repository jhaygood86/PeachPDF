namespace PeachBrackets.Scripting.Tests;

/// <summary>What a script reads of the layout and the cascade: computed values (including a formula's) and the geometry of what a formula holds.</summary>
public class LayoutReadGapTests
{
    private static async Task<List<string>> LogAsync(string body, string script, string head = "")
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
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body + "<script>" + script + "</script>", head), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return logger.Texts;
    }

    private const string Reader = "function cs(id, p) { return getComputedStyle(document.getElementById(id)).getPropertyValue(p); }\n";

    private const string Formula = """
        <math id="m" display="block">
          <semantics id="sem"><mrow id="r"><mi id="x">x</mi></mrow><annotation id="ann" encoding="text/plain">x</annotation></semantics>
          <mtable id="tb"><mtr id="tr"><mtd id="td"><mn>1</mn></mtd></mtr><mlabeledtr id="lt"><mtd><mi>1</mi></mtd></mlabeledtr></mtable>
          <mfrac id="fr"><mi id="num">a</mi><mi id="den">b</mi></mfrac>
          <mroot id="rt"><mi id="rb">c</mi><mn id="ri">3</mn></mroot>
          <msup id="sp"><mi id="sb">d</mi><mn id="se">2</mn></msup>
          <mover id="ov" accent="true"><mi>x</mi><mo id="acc">^</mo></mover>
          <munder id="un" accentunder="true"><mi>x</mi><mo id="un1">_</mo></munder>
          <munder id="un2"><mi>x</mi><mo id="un3">_</mo></munder>
          <munderover id="uo" accentunder="true" accent="true"><mi>x</mi><mo id="uo1">_</mo><mo id="uo2">^</mo></munderover>
          <mrow id="lvl" scriptlevel="+1"><mi id="l2" scriptlevel="-1">z</mi></mrow>
          <mrow id="abs" scriptlevel="3"><mi id="abs2">q</mi></mrow>
          <mrow id="ds" displaystyle="false"><mi id="ds2">q</mi></mrow>
          <mrow id="dt" displaystyle="true"><mi id="dt2">q</mi></mrow>
          <mrow id="cd" style="math-depth: 2"><mi id="cd2">q</mi></mrow>
          <mrow id="ca" style="math-depth: add(1)"><mi id="ca2">q</mi></mrow>
          <mrow id="cs1" style="math-style: compact"><mi id="cs2">q</mi></mrow>
        </math>
        <math id="m2" display="block" style="math-style: compact"><mi id="m2i">x</mi></math>
        <math id="m3" style="math-style: normal"><mi id="m3i">x</mi></math>
        <math id="m4"><mfrac id="f4"><mrow id="fn" style="math-style: normal"><mi>q</mi></mrow><mi>b</mi></mfrac>
          <maction id="mac"><mi id="ma1">a</mi><mi id="ma2">b</mi></maction>
          <mspace id="msp" width="2em"><mi id="mspin">x</mi></mspace></math>
        """;

    [Fact]
    public async Task AFormulasElements_ResolveDisplay_ToWhatTheUserAgentSheetGivesThem()
    {
        var log = await LogAsync(Formula, Reader + """
            Log.info(['ann', 'sem', 'r', 'tb', 'tr', 'lt', 'td', 'ma1', 'ma2', 'm', 'm2i'].map(function (id) { return id + '=' + cs(id, 'display'); }).join(' '));
            Log.info('td text-align=' + cs('td', 'text-align'));
            """);

        Assert.Equal(
        [
            "ann=none sem=inline r=block math tb=inline-table tr=table-row lt=table-row td=table-cell ma1=block math ma2=none m=block m2i=inline",
            "td text-align=center",
        ], log);
    }

    [Fact]
    public async Task AFormulasMathDepthAndStyle_FollowTheScriptsFractionsAndRootsThatNestInIt()
    {
        var log = await LogAsync(Formula, Reader + """
            var ids = ['m', 'num', 'rt', 'rb', 'ri', 'sp', 'sb', 'se', 'ov', 'acc', 'uo1', 'uo2', 'un1', 'un3', 'lvl', 'l2', 'abs', 'abs2', 'ds2', 'dt2', 'cd', 'cd2', 'ca2', 'cs2', 'tb', 'td',
                       'm2', 'm2i', 'm3', 'm3i', 'f4', 'fn', 'mac'];
            ids.forEach(function (id) { Log.info(id + ' ' + cs(id, 'math-depth') + ' ' + cs(id, 'math-style') + ' ' + cs(id, 'font-size')); });
            """);

        Assert.Equal(
        [
            "m 0 normal 16px", "num 0 compact 16px", "rt 0 normal 16px", "rb 0 normal 16px", "ri 2 compact 8.0656px", "sp 0 normal 16px", "sb 0 normal 16px",
            "se 1 compact 11.36px", "ov 0 normal 16px", "acc 0 compact 16px", "uo1 0 compact 16px", "uo2 0 compact 16px", "un1 0 compact 16px", "un3 1 compact 11.36px", "lvl 1 normal 11.36px", "l2 0 normal 16px",
            "abs 3 normal 5.7266px", "abs2 3 normal 5.7266px", "ds2 0 compact 16px", "dt2 0 normal 16px", "cd 2 normal 8.0656px", "cd2 2 normal 8.0656px",
            "ca2 1 normal 11.36px", "cs2 0 compact 16px", "tb 0 compact 16px", "td 0 compact 16px",
            "m2 0 compact 16px", "m2i 0 compact 16px", "m3 0 normal 16px", "m3i 0 normal 16px", "f4 0 compact 16px", "fn 1 normal 11.36px", "mac 0 compact 16px",
        ], log);
    }

    [Fact]
    public async Task AnElementInsideAnMspace_HasNoBox_AndTheMspaceItselfTakesItsWidth()
    {
        var log = await LogAsync(Formula, """
            var inner = document.getElementById('mspin').getBoundingClientRect(), space = document.getElementById('msp').getBoundingClientRect();
            Log.info([inner.x, inner.y, inner.width, inner.height].join(',') + ' ' + (space.width > 0));
            """);

        Assert.Equal(["0,0,0,0 true"], log);
    }

    [Fact]
    public async Task LengthsAndColors_AreReadInTheFormTheCssomResolvesThemTo()
    {
        var log = await LogAsync("""
            <div id="box" style="padding: 10px 20px; margin: 5px 7px; border: 3px solid red; text-indent: 12pt; line-height: 18pt; letter-spacing: 2px; word-spacing: 3px; font-weight: bold; font-family: TestSans, serif; font-size: 20px"></div>
            <div id="bc" style="border-width: 1px 2px 3px 4px; border-style: solid dashed; border-color: red green blue yellow"></div>
            <div id="bn" style="word-spacing: normal; letter-spacing: normal; line-height: normal; font-weight: normal; color: transparent"></div>
            <div id="bw" style="font-weight: 600"></div>
            <div id="bo" style="overflow: hidden scroll"></div>
            """, Reader + """
            function read(id, props) { return id + ': ' + props.map(function (p) { return p + '=' + cs(id, p); }).join('; '); }
            Log.info(read('box', ['padding-left', 'padding-right', 'padding-top', 'padding-bottom', 'margin-left', 'margin-right', 'margin-top', 'margin-bottom', 'border-left-width', 'border-right-width', 'border-top-width', 'border-bottom-width', 'border-width']));
            Log.info(read('box', ['text-indent', 'line-height', 'letter-spacing', 'word-spacing', 'font-weight', 'font-family', 'font-size', 'overflow']));
            Log.info(read('bc', ['border-width', 'border-style', 'border-color']));
            Log.info(read('bn', ['word-spacing', 'letter-spacing', 'line-height', 'font-weight', 'color']));
            Log.info(read('bo', ['overflow']));
            Log.info(read('bw', ['font-weight']));
            """);

        Assert.Equal(
        [
            "box: padding-left=20px; padding-right=20px; padding-top=10px; padding-bottom=10px; margin-left=7px; margin-right=7px; margin-top=5px; margin-bottom=5px; "
            + "border-left-width=3px; border-right-width=3px; border-top-width=3px; border-bottom-width=3px; border-width=3px",
            "box: text-indent=16px; line-height=24px; letter-spacing=2px; word-spacing=3px; font-weight=700; font-family=TestSans, serif; font-size=20px; overflow=visible",
            "bc: border-width=1px 2px 3px 4px; border-style=solid dashed; border-color=rgb(255, 0, 0) rgb(0, 128, 0) rgb(0, 0, 255) rgb(255, 255, 0)",
            "bn: word-spacing=0px; letter-spacing=normal; line-height=normal; font-weight=400; color=rgba(0, 0, 0, 0)",
            "bo: overflow=hidden scroll",
            "bw: font-weight=600",
        ], log);
    }

    [Fact]
    public async Task ComputedStyleOfADetachedElement_IsItsStyleAttribute_UnlessThePolicyForbidsInlineStyle()
    {
        const string Read = """
            var el = document.createElement('div');
            el.setAttribute('style', 'color: red');
            Log.info('[' + getComputedStyle(el).getPropertyValue('color') + ']');
            """;
        string Meta(string policy) => $"<meta http-equiv=\"Content-Security-Policy\" content=\"{policy}\">";

        Assert.Equal(["[red]"], await LogAsync(string.Empty, Read));
        Assert.Equal(["[]"], await LogAsync(string.Empty, Read, Meta("style-src 'none'")));
        Assert.Equal(["[red]"], await LogAsync(string.Empty, Read, Meta("style-src 'none'; style-src-attr 'unsafe-inline'")));
        Assert.Equal(["[red]"], await LogAsync(string.Empty, Read, "<meta http-equiv=\"refresh\" content=\"style-src 'none'\"><meta http-equiv=\"content-security-policy\">"));
    }
}
