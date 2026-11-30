using PeachDrawing;
using PeachDrawing.Core;

namespace PeachBrackets.Scripting.Tests;

/// <summary>JavaScript run by the Jint host, checked by what the document is afterwards: its tree, and what is laid out and painted.</summary>
public class JintScriptHostTests
{
    private sealed class Reporter
    {
        public CollectingLogger Logger { get; } = new();

        public List<string> Errors => Logger.Errors;

        public List<string> Console => Logger.Messages;

        public JintScriptHost Host(Action<JintScriptOptions>? configure = null)
        {
            var options = new JintScriptOptions { Logger = Logger };
            configure?.Invoke(options);
            return new JintScriptHost(options);
        }
    }

    private static async Task<(Reporter Reporter, RasterRenderContext Context, HtmlDocument Document)> RunAsync(
        string body, Action<JintScriptOptions>? configure = null, string head = "")
    {
        var reporter = new Reporter();
        var context0 = await TestDocument.NewContextAsync();
        var (context, document) = await TestDocument.LoadAsync(
            TestDocument.Wrap(body, head),
            new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 400, ScriptHost = reporter.Host(configure), MeasuringCanvasFactory = () => context0.CreateCanvas(1, 1) });
        return (reporter, context, document);
    }

    [Fact]
    public async Task AnInlineScript_ChangesTheDocumentBeforeItIsLaidOut()
    {
        var (reporter, context, document) = await RunAsync(
            "<div id=box></div><script>var b = document.getElementById('box'); b.style.width = '100pt'; b.style.height = '50pt'; b.style.background = 'rgb(255, 0, 0)';</script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        var bounds = document.GetElementBounds("box")!.Value;
        Assert.Equal(100, bounds.Width, 1);
        Assert.Equal(50, bounds.Height, 1);
        using var canvas = await TestDocument.PaintAsync(context, document);
        Assert.Equal(255, TestDocument.Pixel(canvas, (int)bounds.X + 10, (int)bounds.Y + 10).R);
    }

    [Fact]
    public async Task Scripts_CanBuildElementsAndText()
    {
        var (reporter, _, document) = await RunAsync(@"<ul id=list></ul><script>
            for (var i = 0; i < 3; i++) {
                var li = document.createElement('li');
                li.id = 'item' + i;
                li.textContent = 'Item ' + i;
                li.className = 'row';
                document.getElementById('list').appendChild(li);
            }
            document.body.insertAdjacentHTML('beforeend', '<p id=\'tail\'>tail &amp; more</p>');
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.NotNull(document.GetElement("item0"));
        Assert.NotNull(document.GetElement("item2"));
        Assert.Equal("row", document.GetAttribute(document.GetElement("item1")!, "class"));
        Assert.NotNull(document.GetElement("tail"));
    }

    [Fact]
    public async Task Selectors_ClassList_AndAttributes_Work()
    {
        var (reporter, _, document) = await RunAsync(@"<div id=a class='x y'></div><div id=b></div><script>
            var a = document.querySelector('#a.x');
            a.classList.add('z'); a.classList.remove('x'); a.classList.toggle('y');
            a.setAttribute('data-n', a.classList.contains('z') ? 'yes' : 'no');
            var all = document.querySelectorAll('div');
            document.getElementById('b').setAttribute('data-count', String(all.length));
            document.getElementById('b').dataset.ignored = 1;
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        var a = document.GetElement("a")!;
        Assert.Equal("z", document.GetAttribute(a, "class"));
        Assert.Equal("yes", document.GetAttribute(a, "data-n"));
        Assert.Equal("2", document.GetAttribute(document.GetElement("b")!, "data-count"));
    }

    [Fact]
    public async Task Timers_AndAnimationFrames_RunOnAVirtualClock_UntilThePageSettles()
    {
        var (reporter, _, document) = await RunAsync(@"<div id=t></div><script>
            var order = [];
            setTimeout(function () { order.push('t100'); }, 100);
            setTimeout(function () { order.push('t10'); }, 10);
            requestAnimationFrame(function () { order.push('raf'); });
            var n = 0;
            var h = setInterval(function () { if (++n == 3) { clearInterval(h); order.push('iv'); } }, 20);
            Promise.resolve().then(function () { order.push('micro'); });
            setTimeout(function () { document.getElementById('t').setAttribute('data-order', order.join(',')); }, 500);
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("micro,t10,raf,iv,t100", document.GetAttribute(document.GetElement("t")!, "data-order"));
    }

    [Fact]
    public async Task LifecycleEvents_AndListeners_RunInOrder()
    {
        var (reporter, _, document) = await RunAsync(@"<div id=t></div><script>
            var log = [];
            document.addEventListener('DOMContentLoaded', function () { log.push('dcl:' + document.readyState); });
            window.addEventListener('load', function () { log.push('load:' + document.readyState); });
            var t = document.getElementById('t');
            t.addEventListener('click', function (e) { log.push('target'); });
            document.body.addEventListener('click', function (e) { log.push('bubble:' + (e.target === t) + ':' + (e.currentTarget === document.body)); }, false);
            document.body.addEventListener('click', function (e) { log.push('capture'); }, true);
            t.dispatchEvent(new Event('click', { bubbles: true }));
            var c = new CustomEvent('ping', { detail: 7 }); t.addEventListener('ping', function (e) { log.push('detail:' + e.detail); }); t.dispatchEvent(c);
            window.onload = function () { document.getElementById('t').setAttribute('data-log', log.join('|')); };
            document.readyState == 'loading' && log.push('loading');
        </script>");

        Assert.Empty(reporter.Errors.Select(e => e));
        Assert.Equal("capture|target|bubble:true:true|detail:7|loading|dcl:interactive|load:complete", document.GetAttribute(document.GetElement("t")!, "data-log"));
    }

    [Fact]
    public async Task AnAttributeHandler_OnTheBody_RunsAtLoad()
    {
        var reporter = new Reporter();
        var (_, document) = await TestDocument.LoadAsync(
            "<!DOCTYPE html><html><body onload=\"document.getElementById('t').setAttribute('data-ok', 'yes')\"><div id=t></div></body></html>",
            new HtmlDocumentOptions { ScriptHost = reporter.Host() });

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("yes", document.GetAttribute(document.GetElement("t")!, "data-ok"));
    }

    [Fact]
    public async Task AScriptThatThrows_IsReported_AndTheRestStillRuns()
    {
        var (reporter, _, document) = await RunAsync(@"<div id=t></div>
            <script>throw new Error('boom');</script>
            <script>this is not javascript</script>
            <script>document.getElementById('t').setAttribute('data-after', 'ran');</script>");

        Assert.Equal(2, reporter.Errors.Count);
        Assert.Contains("boom", reporter.Errors[0]);
        Assert.Equal("ran", document.GetAttribute(document.GetElement("t")!, "data-after"));
    }

    [Fact]
    public async Task AnInfiniteLoop_IsStoppedByTheTimeout()
    {
        var (reporter, _, document) = await RunAsync(
            "<div id=t></div><script>while (true) {}</script><script>document.getElementById('t').setAttribute('data-after', 'ran');</script>",
            o => o.ScriptTimeout = TimeSpan.FromMilliseconds(200));

        Assert.Single(reporter.Errors);
        Assert.Equal("ran", document.GetAttribute(document.GetElement("t")!, "data-after"));
    }

    [Fact]
    public async Task Console_GoesToTheSink()
    {
        var (reporter, _, _) = await RunAsync("<script>console.log('a', 1); console.error('b');</script>");

        Assert.Equal(["Information:a 1", "Error:b"], reporter.Console);
    }

    [Fact]
    public async Task AReftestWaitPage_IsCompleteWhenTheClassIsRemovedByATimer()
    {
        var reporter = new Reporter();
        var html = "<!DOCTYPE html><html class=reftest-wait><body><div id=t></div><script>setTimeout(function () { document.getElementById('t').style.width = '40pt'; document.documentElement.classList.remove('reftest-wait'); }, 50);</script></body></html>";
        var (_, document) = await TestDocument.LoadAsync(html, new HtmlDocumentOptions { ScriptHost = reporter.Host() });

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Null(document.GetAttribute(document.GetElement("t")!, "class"));
        Assert.Contains("width: 40pt", document.GetAttribute(document.GetElement("t")!, "style"));
    }

    [Fact]
    public async Task ExternalScripts_AreLoadedThroughTheDocumentsLoader()
    {
        var requested = new List<string>();
        var context = await TestDocument.NewContextAsync();
        context.ResourceLoader = uri =>
        {
            requested.Add(uri.ToString());
            return ValueTask.FromResult<RNetworkResponse?>(uri.AbsolutePath.EndsWith("lib.js", StringComparison.Ordinal)
                ? new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("window.fromLib = 'yes';")), new() { ["Content-Type"] = ["text/javascript"] })
                : null);
        };

        var reporter = new Reporter();
        using var document = await HtmlDocument.LoadAsync(
            "<!DOCTYPE html><html><head><base href=\"http://test.invalid/dir/\"></head><body><div id=t></div><script src=\"lib.js\"></script>"
            + "<script>document.getElementById('t').setAttribute('data-lib', window.fromLib);</script></body></html>",
            context, new HtmlDocumentOptions { ScriptHost = reporter.Host() });

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Contains("http://test.invalid/dir/lib.js", requested);
        Assert.Equal("yes", document.GetAttribute(document.GetElement("t")!, "data-lib"));
    }

    [Fact]
    public async Task LayoutReads_SeeTheDocumentAsTheScriptLeftItSoFar()
    {
        var (reporter, _, document) = await RunAsync(@"<style>#a { width: 120px; height: 30px; background: rgb(0,128,0) } #b { color: rgb(1, 2, 3) }</style><div id=a></div><p id=b>text</p><div id=out></div><script>
            var a = document.getElementById('a');
            var first = a.offsetWidth + 'x' + a.offsetHeight;
            a.style.width = '200px';
            var r = a.getBoundingClientRect();
            var cs = getComputedStyle(document.getElementById('b'));
            document.getElementById('out').setAttribute('data-r', first + '|' + Math.round(r.width) + '|' + cs.color + '|' + cs.display);
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("120x30|200|rgb(1, 2, 3)|block", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Fact]
    public async Task ComputedDisplay_IsTheCascadedValue_NotWhatBoxGenerationMadeOfIt()
    {
        // A span with a block in it is split into line pieces and block pieces by box generation, and an image that is a block gets a wrapper: neither changes what the cascade computed.
        var (reporter, _, document) = await RunAsync(@"<style>#img { display: block }</style><span id=s>a<div>b</div>c</span><img id=img width=4 height=4 src='data:image/svg+xml,%3Csvg xmlns=%22http://www.w3.org/2000/svg%22 width=%224%22 height=%224%22/%3E'><div id=out></div><script>
            var d = function (id) { return getComputedStyle(document.getElementById(id)).display; };
            document.getElementById('out').setAttribute('data-r', d('s') + '|' + d('img'));
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("inline|block", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Fact]
    public async Task ComputedPositionAndFloat_AreTheCascadedValues_NotWhatBoxGenerationMadeOfThem()
    {
        // An absolutely positioned image stands inside a wrapper that is the positioned box, and a fixed box inside a contain: paint ancestor is placed as an absolute one.
        var (reporter, _, document) = await RunAsync(@"<img id=i style='position:absolute' width=4 height=4 src='data:image/svg+xml,%3Csvg xmlns=%22http://www.w3.org/2000/svg%22 width=%224%22 height=%224%22/%3E'><div style='contain:paint'><div id=f style='position:fixed'>x</div></div><div id=out></div><script>
            var p = function (id) { return getComputedStyle(document.getElementById(id)).position; };
            document.getElementById('out').setAttribute('data-r', p('i') + '|' + p('f'));
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("absolute|fixed", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    private const string StyleWriteSheet = "<style>#a { width: 120px; height: 30px; margin-left: 5px } #b { width: 50%; height: 10px } p { color: red }</style>";
    private const string StyleWriteBody = "<div id=a>box</div><div id=b></div><p id=c>a paragraph of text that wraps around inside the box</p><div id=wrap style='width:200px'><span id=s>inline text</span><div id=in>x</div></div><div id=out></div>";
    private const string RectsScript = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var all = ['a', 'b', 'c', 'wrap', 's', 'in'].map(r).join(' | ');";

    [Fact]
    public async Task StyleWrites_AreAppliedToTheLaidOutCopy_AndReadBackAsAFreshLoadWould()
    {
        // The reads come between the writes, so each one is answered after a change of the style attribute.
        var (reporter, _, document) = await RunAsync(StyleWriteSheet + StyleWriteBody + @"<script>" + RectsScript + @"
            var first = all;
            document.getElementById('a').style.width = '200px';
            document.getElementById('b').style.height = '40px';
            var second = r('a') + ' ' + r('b') + ' ' + r('c');
            document.getElementById('a').style.marginLeft = '30px';
            document.getElementById('a').style.removeProperty('width');
            document.getElementById('wrap').style.width = '100px';
            document.getElementById('in').style.paddingTop = '9px';
            document.getElementById('c').style.color = 'blue';
            document.getElementById('out').setAttribute('data-r', first + ' || ' + second + ' || ' + ['a', 'b', 'c', 'wrap', 's', 'in'].map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        // The same document with the final styles in its markup, read once: what each read must have answered at the end.
        var (fresh, _, freshDocument) = await RunAsync(StyleWriteSheet
            + "<div id=a style='margin-left:30px'>box</div><div id=b style='height:40px'></div><p id=c style='color:blue'>a paragraph of text that wraps around inside the box</p><div id=wrap style='width:100px'><span id=s>inline text</span><div id=in style='padding-top:9px'>x</div></div><div id=out></div><script>"
            + RectsScript + @"document.getElementById('out').setAttribute('data-r', all);</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        var written = document.GetAttribute(document.GetElement("out")!, "data-r")!;
        var expected = freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!;
        Assert.EndsWith(expected, written);
        var pending = string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text));
        Assert.Contains("loaded the document again 1 times and brought it up to date", pending);
        Assert.DoesNotContain("brought it up to date 0 times", pending);
    }

    private const string ClassWriteSheet = "<style>.wide { width: 220px } .tall { height: 40px } .pad { padding-top: 11px } #wrap .tall { height: 70px } .on + p { margin-left: 17px } .red { color: red }</style>";

    [Theory]
    [InlineData("")]
    [InlineData("<style>.x { color: blue }</style>")]
    public async Task ClassWrites_AreAppliedToTheLaidOutCopy_AndReadBackAsAFreshLoadWould(string extra)
    {
        var (reporter, _, document) = await RunAsync(extra + ClassWriteSheet
            + "<div id=a>box</div><div id=wrap><div id=in>x</div><div id=on>on</div><p id=after>after the one that is on</p></div><div id=out></div><script>" + RectsScript2 + @"
            var first = all;
            document.getElementById('a').className = 'wide';
            document.getElementById('in').classList.add('tall');
            var second = r('a') + ' ' + r('in');
            document.getElementById('a').classList.add('pad');
            document.getElementById('wrap').classList.add('red');
            document.getElementById('on').classList.add('on');
            document.getElementById('out').setAttribute('data-r', first + ' || ' + second + ' || ' + ['a', 'wrap', 'in', 'on', 'after'].map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(extra + ClassWriteSheet
            + "<div id=a class='wide pad'>box</div><div id=wrap class=red><div id=in class=tall>x</div><div id=on class=on>on</div><p id=after>after the one that is on</p></div><div id=out></div><script>"
            + RectsScript2 + @"document.getElementById('out').setAttribute('data-r', all);</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        var written = document.GetAttribute(document.GetElement("out")!, "data-r")!;
        var expected = freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!;
        Assert.EndsWith(expected, written);
        var pending = string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text));
        Assert.DoesNotContain("brought it up to date 0 times", pending);
    }

    private const string RectsScript2 = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var all = ['a', 'wrap', 'in', 'on', 'after'].map(r).join(' | ');";

    private const string TextSheet = "<style>#box { width: 150px } #head { text-transform: uppercase } #pre { white-space: pre }</style>";
    private const string TextRects = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var all = ['box', 'head', 'below', 'pre'].map(r).join(' | ');";

    [Fact]
    public async Task TextWrites_AreAppliedToTheLaidOutCopy_AndReadBackAsAFreshLoadWould()
    {
        var (reporter, _, document) = await RunAsync(TextSheet
            + "<div id=box>short</div><h2 id=head>a heading</h2><div id=below>below</div><div id=pre>x  y</div><div id=out></div><script>" + TextRects + @"
            var first = all;
            document.getElementById('box').textContent = 'a much longer run of text that has to wrap onto several lines inside the box';
            var second = r('box') + ' ' + r('below');
            document.getElementById('head').firstChild.data = 'another heading, longer than before';
            document.getElementById('out').setAttribute('data-r', first + ' || ' + second + ' || ' + ['box', 'head', 'below', 'pre'].map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(TextSheet
            + "<div id=box>a much longer run of text that has to wrap onto several lines inside the box</div><h2 id=head>another heading, longer than before</h2><div id=below>below</div><div id=pre>x  y</div><div id=out></div><script>"
            + TextRects + @"document.getElementById('out').setAttribute('data-r', all);</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        var written = document.GetAttribute(document.GetElement("out")!, "data-r")!;
        var expected = freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!;
        Assert.EndsWith(expected, written);
        var pending = string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text));
        Assert.DoesNotContain("brought it up to date 0 times", pending);
    }

    private const string RebuildSheet = "<style>#list { width: 300px } li { margin: 2px } .big { font-size: 24px } p { margin: 4px 0 } #last { height: 20px }</style>";
    private const string RebuildFirst = "<div id=pre>before</div><div id=list><p id=old>old paragraph</p></div><div id=mid>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div>";
    private const string RebuildIds = "['pre', 'list', 'mid', 'ul', 'last']";

    private const string TinyPng = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

    [Theory]
    [InlineData("<table id=t><thead><tr><th>head</th><th>other</th></tr></thead><tbody><tr><td>cell</td><td>another cell with more text</td></tr><tr><td colspan=2>wide</td></tr></tbody></table><p id=p2>after the table</p>")]
    [InlineData("<img id=t src=\"" + TinyPng + "\" style=\"width:40px;height:30px\"><p id=p2>after the image</p>")]
    [InlineData("<p id=t><input type=text value=abc> <button>go</button> <select><option>a</option><option selected>b</option></select></p><textarea id=p2>hello there</textarea>")]
    [InlineData("<svg id=t width=60 height=40><rect width=30 height=20 fill=red></rect><circle cx=40 cy=20 r=10></circle></svg><p id=p2>after the graphic</p>")]
    [InlineData("<fieldset id=t><legend>legend</legend><label>name <input></label></fieldset><p id=p2>x</p>")]
    public async Task ChildListWrites_WithTablesImagesFormsAndGraphics_ReadBackAsAFreshLoadWould(string markup)
    {
        var read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['pre', 'list', 'mid', 'ul', 'last', 't', 'p2'];";
        var (reporter, _, document) = await RunAsync(RebuildSheet + RebuildFirst + "<div id=out></div><script>" + read
            + "var m = document.getElementById('mid').getBoundingClientRect().top; document.getElementById('list').innerHTML = '" + markup.Replace("'", "\\'")
            + @"'; document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(RebuildSheet
            + "<div id=pre>before</div><div id=list>" + markup + "</div><div id=mid>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div><div id=out></div><script>" + read
            + "document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
        var pending = string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text));
        Assert.Contains("loaded the document again 1 times", pending);
    }

    [Theory]
    [InlineData("<style>#list p::before { content: counter(c) '. '; counter-increment: c } #last::before { content: counter(c); display: block }</style>", "<p id=t>one</p><p id=p2>two</p><p>three</p>")]
    [InlineData("<style>q { quotes: '<' '>' }</style>", "<p id=t>a <q>quote</q> and <q>another</q></p><p id=p2>x</p>")]
    [InlineData("<style>.c { display: contents } .c > span { margin-left: 9px }</style>", "<div class=c><span id=t>inside contents</span><span id=p2>second</span></div><p>after</p>")]
    [InlineData("<style>.box { container-type: inline-size } @container (min-width: 100px) { .in { margin-left: 20px; color: red } }</style>", "<div class=box id=t><p class=in id=p2>in a container</p></div>")]
    [InlineData("", "<div id=t style=\"float:top; width:100px\">top float</div><p id=p2>after the float</p>")]
    [InlineData("", "<video id=t width=120 height=60></video><p id=p2>after the video</p>")]
    [InlineData("", "<iframe id=t width=100 height=50></iframe><p id=p2>after the frame</p>")]
    [InlineData("", "<canvas id=t width=100 height=40></canvas><p id=p2>after the canvas</p>")]
    [InlineData("", "<object id=t data=\"data:text/html,x\" width=60 height=30></object><p id=p2>after</p>")]
    [InlineData("", "<math id=t><mfrac><mi>a</mi><mn>2</mn></mfrac></math><p id=p2>after the formula</p>")]
    [InlineData("<style>figure:has(> img.x) { margin-left: 30px } ::selection { color: red } .card:has(.nothing) { color: blue }</style>", "<figure id=t><figcaption>cap</figcaption></figure><p id=p2>after</p>")]
    [InlineData("", "<noscript id=t>enable scripts</noscript><p id=p2>x</p><template><p>t</p></template><time id=p3>now</time><bdi>b</bdi>")]
    public async Task ChildListWrites_WithCountersContentsAndPlayers_ReadBackAsAFreshLoadWould(string extra, string markup)
    {
        var read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['pre', 'list', 'mid', 'ul', 'last', 't', 'p2'];";
        var (reporter, _, document) = await RunAsync(extra + RebuildSheet + RebuildFirst.Replace("<div id=last>last</div>", "<div id=last><p>numbered after</p></div>") + "<div id=out></div><script>" + read
            + "var m = document.getElementById('mid').getBoundingClientRect().top; document.getElementById('list').innerHTML = '" + markup.Replace("'", "\\'")
            + @"'; document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(extra + RebuildSheet
            + "<div id=pre>before</div><div id=list>" + markup + "</div><div id=mid>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last><p>numbered after</p></div><div id=out></div><script>" + read
            + "document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
        Assert.Contains("loaded the document again 1 times", string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text)));
    }

    [Fact]
    public async Task ScriptMadeSvgElements_InTheHtmlNamespace_AreFollowedInPlace_AndReadBackAsAFreshLoadWould()
    {
        // createElement('svg') makes an element in the HTML namespace; the builder makes an svg box of it by its name, as the load would.
        const string make = @"var svg = document.createElement('svg'); svg.setAttribute('width', '40'); svg.setAttribute('height', '30');
            var p = document.createElement('path'); p.setAttribute('d', 'M0 0 L10 10'); svg.appendChild(p);
            var host = document.getElementById('list'); host.appendChild(svg); host.appendChild(document.createElement('p')).textContent = 'after the graphic';";
        const string read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['pre', 'list', 'mid', 'ul', 'last'];";
        var (reporter, _, document) = await RunAsync(RebuildSheet + RebuildFirst + "<div id=out></div><script>" + read
            + "ids.map(r); " + make + " document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(RebuildSheet + RebuildFirst + "<div id=out></div><script>" + read
            + make + " document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
        Assert.Contains("loaded the document again 1 times", string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text)));
    }

    [Fact]
    public async Task ComputedStyleReads_AfterWrites_NeedNoLayout_AndAreTheSameAfterOne()
    {
        // A read of style alone is answered from the updated boxes with the layout left for later; the values must be those a layout leaves and a fresh load has.
        const string props = "['display','position','float','width','height','min-width','margin-top','margin-left','padding-left','border-top-width','color','background-color','font-size','font-weight','line-height','text-align','overflow','visibility','opacity','flex-grow','z-index','box-sizing','content','top','left']";
        const string read = @"var rect = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['pre', 'list', 'mid', 'ul', 'last', 'n1', 'n2'];
            var style = function () { return ids.map(function (id) { var cs = getComputedStyle(document.getElementById(id)); return " + props + @".map(function (p) { return cs.getPropertyValue(p); }).join('/'); }).join(' | '); };";
        const string markup = "<p id=n1 class=big>new one</p><div id=n2 style=\"float: left; width: 50px; margin: 3px\">float</div>";
        var (reporter, _, document) = await RunAsync(RebuildSheet + RebuildFirst + "<div id=out></div><script>" + read + @"
            ['pre', 'list', 'mid', 'ul', 'last', 'old'].map(rect);
            document.getElementById('list').innerHTML = '" + markup + @"';
            document.getElementById('mid').className = 'big';
            var deferred = style();
            var geometry = ['pre', 'list', 'mid', 'ul', 'last', 'n1', 'n2'].map(rect).join(' | ');
            var after = style();
            document.getElementById('out').setAttribute('data-r', deferred + ' ## ' + after + ' ## ' + geometry);
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(RebuildSheet
            + "<div id=pre>before</div><div id=list>" + markup + "</div><div id=mid class=big>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div><div id=out></div><script>" + read + @"
            var s = style();
            var geometry = ['pre', 'list', 'mid', 'ul', 'last', 'n1', 'n2'].map(rect).join(' | ');
            document.getElementById('out').setAttribute('data-r', s + ' ## ' + style() + ' ## ' + geometry);
        </script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        var written = document.GetAttribute(document.GetElement("out")!, "data-r")!.Split(" ## ");
        var expected = freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!.Split(" ## ");
        Assert.Equal(written[0], written[1]);
        Assert.Equal(expected[0], written[0]);
        Assert.Equal(expected[2], written[2]);
    }

    // What a script adds among the blocks a block holds is made in place, without making those again, unless a rule that depends on position can match one of them; every other
    // shape of change makes the block again. Either way the document reads back as a fresh load of the same markup would.
    [Theory]
    [InlineData("", "<div id=t>new</div>", "end", true)]
    [InlineData("", "<div id=t>x</div> <p id=p2>y</p> ", "end", true)]
    [InlineData("", "<div id=t style=\"float: left; width: 30px\">f</div><div id=p2 style=\"position: absolute; top: 5px\">p</div>", "end", true)]
    [InlineData("", "<section id=t><h2>h</h2><p>para <b>b</b></p><ul><li>i</li></ul></section>", "end", true)]
    [InlineData("<style>.a + .b { margin-left: 9px } p ~ div { padding-left: 7px }</style>", "<div class=b id=t>after a</div><div id=p2>after p</div>", "end", true)]
    [InlineData("", "<div id=t style=\"display: none\">hidden</div><div id=p2>shown</div>", "end", true)]
    [InlineData("", "<img id=t width=10 height=10 style=\"display: block\" src=\"IMG\"><div id=p2>after</div>", "end", true)]
    [InlineData("<style>#list { counter-reset: c } #list > div::before { counter-increment: c; content: counter(c) '. ' }</style>", "<div id=t>one</div><div id=p2>two</div>", "end", true)]
    [InlineData("<style>#list > :last-child { color: red; margin-bottom: 11px }</style>", "<div id=t>x</div>", "end", false)]
    [InlineData("<style>li:last-child { color: red } .box blockquote :nth-last-child(1) { margin: 2px }</style>", "<div id=t>x</div>", "end", true)]
    [InlineData("", "<span id=t>inline</span>", "end", false)]
    [InlineData("", "tail text<div id=t>x</div>", "end", false)]
    [InlineData("", "<div id=t>first</div>", "start", true)]
    [InlineData("", "<div id=t>between</div><section id=p2>and</section>", "middle", true)]
    [InlineData("<style>#list > :first-child { color: red }</style>", "<div id=t>first</div>", "start", false)]
    [InlineData("<style>div:nth-child(2n) { margin-left: 5px }</style>", "<div id=t>between</div>", "middle", false)]
    [InlineData("<style>.a + .a { margin-left: 9px }</style>", "<div id=t>between</div>", "middle", false)]
    [InlineData("<style>p ~ .nope { margin-left: 5px }</style>", "<div id=t class=nope>between</div>", "middle", true)]
    [InlineData("<style>li:first-child { color: red } section:nth-child(3) { margin: 1px }</style>", "<div id=t>first</div>", "start", true)]
    public Task InsertedChildren_AreMadeInPlace_AndReadBackAsAFreshLoadWould(string extra, string inserted, string where, bool expectInPlace) =>
        InsertedChildrenAsync(extra, inserted, where, expectInPlace, "<div class=a id=a1>one</div>", "<p id=a2>two</p><div class=a id=a3>three</div>");

    // Beside what the load makes more of than the elements: a block image in a block of its own, a graphic whose elements are numbered and dropped, a shadow host.
    [Theory]
    [InlineData("<div id=t>after</div>", "end", true)]
    [InlineData("<div id=t>first</div>", "start", true)]
    [InlineData("<div id=t>between</div>", "middle", true)]
    public Task InsertedChildren_BesideImagesGraphicsAndShadowHosts_AreMadeInPlace_AndReadBackAsAFreshLoadWould(string inserted, string where, bool expectInPlace) =>
        InsertedChildrenAsync("<style>.g { display: block } #host { display: block; border: 1px solid }</style>", inserted, where, expectInPlace,
            "<img class=g id=a1 width=12 height=8 src=\"IMG\"><svg class=g id=sv width=20 height=10><g><rect width=5 height=5 /><path d=\"M0 0L5 5\" /></g></svg>",
            "<div id=a2 class=a>two</div><div id=host><template shadowrootmode=open><p id=in>in the shadow</p><slot></slot></template><span id=a3>light</span></div>");

    private async Task InsertedChildrenAsync(string extra, string inserted, string where, bool expectInPlace, string first, string second)
    {
        inserted = inserted.Replace("IMG", TinyPng);
        first = first.Replace("IMG", TinyPng);
        var inPlace = 0;
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "PeachBrackets",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.OperationName == "probe.insert" && activity.GetTagItem("refused") is null)
                    Interlocked.Increment(ref inPlace);
            },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        const string read = @"var r = function (id) { var e = document.getElementById(id); if (!e) return '-'; var b = e.getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['pre', 'list', 'a1', 'a2', 'a3', 'sv', 'host', 't', 'p2', 'mid', 'ul', 'last'];";
        var markup = inserted.Replace("\\", "\\\\").Replace("'", "\\'");
        var (position, target) = where switch
        {
            "start" => ("afterbegin", "list"),
            "middle" => ("beforebegin", "a2"),
            _ => ("beforeend", "list"),
        };

        var (reporter, _, document) = await RunAsync(extra + RebuildSheet + "<div id=pre>before</div><div id=list>" + first + second + "</div><div id=mid>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div><div id=out></div><script>" + read + @"
            ids.map(r);
            document.getElementById('" + target + @"').insertAdjacentHTML('" + position + @"', '" + markup + @"');
            document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var content = where switch
        {
            "start" => inserted + first + second,
            "middle" => first + inserted + second,
            _ => first + second + inserted,
        };
        var (fresh, _, freshDocument) = await RunAsync(extra + RebuildSheet + "<div id=pre>before</div><div id=list>" + content + "</div><div id=mid>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div><div id=out></div><script>" + read + @"
            document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));
        </script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
        Assert.Contains("loaded the document again 1 times", string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text)));
        if (expectInPlace)
            Assert.True(Volatile.Read(ref inPlace) > 0, "the inserted children were not made in place");
    }

    // However many times a script changes the page and reads where things are, one document is made for the page: its own boxes are made from the live DOM and kept up to date,
    // and not a second document made from it for each answer.
    [Fact]
    public async Task APageWhoseScriptsChangeTheDomAndReadLayout_IsOneDocument()
    {
        const string marker = "<!--one-document-marker-7421-->";
        var loaded = new System.Collections.Concurrent.ConcurrentBag<(int Context, string Source)>();
        using var listener = new System.Diagnostics.ActivityListener
        {
            ShouldListenTo = source => source.Name == "PeachBrackets",
            Sample = (ref System.Diagnostics.ActivityCreationOptions<System.Diagnostics.ActivityContext> _) => System.Diagnostics.ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.OperationName == "document.load" && activity.GetTagItem("context") is int context)
                    loaded.Add((context, activity.GetTagItem("source") as string ?? string.Empty));
            },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(listener);

        const string read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };";
        var (reporter, context, document) = await RunAsync(marker + RebuildSheet + RebuildFirst + "<div id=out></div><script>" + read + @"
            var seen = [r('list')];
            document.getElementById('list').innerHTML = '<p id=a>one</p><p id=b>two</p>';
            seen.push(r('b'));
            document.getElementById('list').appendChild(document.createElement('div')).id = 'c';
            document.getElementById('c').textContent = 'three';
            document.getElementById('c').className = 'big';
            seen.push(r('c'));
            document.getElementById('mid').style.height = '40px';
            seen.push(r('last'));
            document.getElementById('out').setAttribute('data-r', seen.join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        using (document)
        {
            var (fresh, _, freshDocument) = await RunAsync(RebuildSheet
                + "<div id=pre>before</div><div id=list><p id=a>one</p><p id=b>two</p><div id=c class=big>three</div></div><div id=mid style=\"height: 40px\">middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div><div id=out></div><script>" + read
                + "document.getElementById('out').setAttribute('data-r', ['list', 'b', 'c', 'last'].map(r).join(' | '));</script>");
            Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

            var written = document.GetAttribute(document.GetElement("out")!, "data-r")!.Split(" | ");
            var expected = freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!.Split(" | ");
            Assert.Equal(expected[1..], written[1..]);
        }

        // Every document made for the page's render context: the page, and nothing else (a copy of it would be one more).
        var mine = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(context);
        Assert.Equal(1, loaded.Count(each => each.Context == mine));
        Assert.Contains(loaded, each => each.Context == mine && each.Source.Contains("one-document-marker-7421", StringComparison.Ordinal));
    }

    // Laying out the boxes again after a change must give what laying out new boxes gives. Each case is a page from the web platform tests that regressed when the boxes of the
    // document were the ones updated in place: the layout of the same boxes kept something of the layout before.
    [Theory]
    [InlineData("flex-wrap",
        "<div id=flex style=\"display: flex; flex-wrap: wrap\"><div id=first><div id=inner style=\"height: 100%; background: green; width: 100px\"></div></div><div style=\"height: ITEMpx\" id=item></div></div>",
        "document.getElementById('item').style.height = '100px';", "500", "100")]
    [InlineData("multicol-fit-content",
        "<div id=flex style=\"columns: 2; column-fill: auto; column-gap: 0; width: fit-content; height: 100px\"><div id=first style=\"width: ITEMpx; height: 100px\"></div><div id=item style=\"width: 50px; height: 100px\"><div id=inner></div></div></div>",
        "document.getElementById('first').style.width = '50px';", "200", "50")]
    public async Task ARelaidOutPage_IsWhatAFreshLoadOfTheSameMarkupGives(string name, string markup, string change, string before, string after)
    {
        _ = name;
        const string read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['flex', 'first', 'inner', 'item'];";
        var (reporter, _, document) = await RunAsync(markup.Replace("ITEM", before) + "<div id=out></div><script>" + read + @"
            ids.map(r);
            " + change + @"
            document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(markup.Replace("ITEM", after) + "<div id=out></div><script>" + read + @"
            document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));
        </script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!.Split(" | "), document.GetAttribute(document.GetElement("out")!, "data-r")!.Split(" | "));
    }

    // A page that is laid out again after a script changed it is painted as a fresh load of the changed markup is: each case is a page from the web platform tests.
    [Theory]
    [InlineData("reversed-list-display-change",
        "<style>.item { display: list-item; } .item:after { content: counter(section); display: list-item; } .table-header { display: table-header-group; }</style>",
        "<ol reversed=reversed><span id=span CLASS><figure class=item></figure></span></ol>",
        "document.getElementById('span').offsetTop; document.getElementById('span').setAttribute('class', 'table-header');", "class=\"table-header\"")]
    public async Task ARelaidOutPage_IsPaintedAsAFreshLoadOfTheSameMarkupIs(string name, string style, string markup, string change, string finalClass)
    {
        _ = name;
        var (reporter, context, document) = await RunAsync(markup.Replace("CLASS", "") + "<script>" + change + "</script>", head: style);
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        var (fresh, freshContext, freshDocument) = await RunAsync(markup.Replace("CLASS", finalClass), head: style);
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        using var painted = await TestDocument.PaintAsync(context, document);
        using var expected = await TestDocument.PaintAsync(freshContext, freshDocument);
        Assert.Equal(expected.ToPixelBuffer().PremultipliedRgba.ToArray(), painted.ToPixelBuffer().PremultipliedRgba.ToArray());
    }

    // A change to the text of a block, and a block added next to it, read together: both are in what the read answers.
    [Fact]
    public async Task ATextChange_ReadWithABlockAddedBesideIt_IsInTheAnswer()
    {
        const string read = @"var w = function (id) { return Math.round(document.getElementById(id).getBoundingClientRect().width); };";
        var (reporter, _, document) = await RunAsync("<div id=box><div id=t style=\"width: max-content\">abc</div></div><div id=out></div><script>" + read + @"
            w('t');
            document.getElementById('t').firstChild.appendData('defghijkl');
            var added = document.createElement('div'); added.id = 'added'; added.textContent = 'x';
            document.getElementById('box').appendChild(added);
            document.getElementById('out').setAttribute('data-r', w('t') + ',' + w('added'));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync("<div id=box><div id=t style=\"width: max-content\">abcdefghijkl</div><div id=added>x</div></div><div id=out></div><script>" + read + @"
            document.getElementById('out').setAttribute('data-r', w('t') + ',' + w('added'));
        </script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    // The same, with the page before the script, the script and the page after it written out.
    [Theory]
    [InlineData("table-cell-made-a-container-with-an-absolute-child",
        "<table><tbody><tr><td>A</td><td id=target>B</td></tr></tbody></table>",
        "var target = document.getElementById('target'); target.getBoundingClientRect(); target.style.position = 'relative'; var a = document.createElement('div'); a.style = 'position: absolute; top: 0; left: 0; width: 100px; height: 100px; background-color: lime'; target.appendChild(a);",
        "<table><tbody><tr><td>A</td><td id=target style=\"position: relative\">B<div style=\"position: absolute; top: 0; left: 0; width: 100px; height: 100px; background-color: lime\"></div></td></tr></tbody></table>")]
    [InlineData("table-cell-made-a-container",
        "<table><tbody><tr><td>A</td><td id=target>B<div style=\"position: absolute; top: 0; left: 0; width: 100px; height: 100px; background-color: lime\"></div></td></tr></tbody></table>",
        "var target = document.getElementById('target'); target.getBoundingClientRect(); target.style.position = 'relative';",
        "<table><tbody><tr><td>A</td><td id=target style=\"position: relative\">B<div style=\"position: absolute; top: 0; left: 0; width: 100px; height: 100px; background-color: lime\"></div></td></tr></tbody></table>")]
    [InlineData("absolute-child-added-to-a-cell-that-is-a-container",
        "<table><tbody><tr><td>A</td><td id=target style=\"position: relative\">B</td></tr></tbody></table>",
        "var target = document.getElementById('target'); target.getBoundingClientRect(); var a = document.createElement('div'); a.style = 'position: absolute; top: 0; left: 0; width: 100px; height: 100px; background-color: lime'; target.appendChild(a);",
        "<table><tbody><tr><td>A</td><td id=target style=\"position: relative\">B<div style=\"position: absolute; top: 0; left: 0; width: 100px; height: 100px; background-color: lime\"></div></td></tr></tbody></table>")]
    [InlineData("nested-grid-relaid-out-after-a-child-is-added",
        "<style>.grid { display: grid; grid-template-columns: minmax(min-content, 100px) auto; } .nested_grid { border: 5px solid; display: grid; justify-items: baseline; overflow-wrap: break-word; }</style><div class=grid><div id=extra_div1><div><div class=nested_grid><p>This content will overflow.</p></div></div></div></div>",
        "document.body.offsetHeight; document.getElementById('extra_div1').appendChild(document.createElement('p'));",
        "<style>.grid { display: grid; grid-template-columns: minmax(min-content, 100px) auto; } .nested_grid { border: 5px solid; display: grid; justify-items: baseline; overflow-wrap: break-word; }</style><div class=grid><div id=extra_div1><div><div class=nested_grid><p>This content will overflow.</p></div></div><p></p></div></div>")]
    public async Task ARelaidOutPage_IsPaintedAsAFreshLoadOfTheFinalMarkupIs(string name, string before, string script, string after)
    {
        _ = name;
        var (reporter, context, document) = await RunAsync(before + "<script>" + script + "</script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        var (fresh, freshContext, freshDocument) = await RunAsync(after);
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        using var painted = await TestDocument.PaintAsync(context, document);
        using var expected = await TestDocument.PaintAsync(freshContext, freshDocument);
        Assert.Equal(expected.ToPixelBuffer().PremultipliedRgba.ToArray(), painted.ToPixelBuffer().PremultipliedRgba.ToArray());
    }

    [Fact]
    public async Task ANestedGridLaidOutAgainAfterABlockIsAddedBesideIt_ReadsAsAFreshLoadDoes()
    {
        const string style = "<style>.grid { display: grid; grid-template-columns: minmax(min-content, 100px) auto; } .nested_grid { border: 5px solid; display: grid; justify-items: baseline; overflow-wrap: break-word; }</style>";
        const string read = @"var r = function (e) { var b = e.getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var all = function () { return [].map.call(document.querySelectorAll('.grid, #extra_div1, .nested_grid, .nested_grid p, #extra_div1 > p'), r).join(' | '); };";
        var (reporter, _, document) = await RunAsync(style + "<div class=grid><div id=extra_div1><div><div class=nested_grid><p>This content will overflow.</p></div></div></div></div><div id=out></div><script>" + read + @"
            all();
            document.getElementById('extra_div1').appendChild(document.createElement('p'));
            document.getElementById('out').setAttribute('data-r', all());
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        var (fresh, _, freshDocument) = await RunAsync(style + "<div class=grid><div id=extra_div1><div><div class=nested_grid><p>This content will overflow.</p></div></div><p></p></div></div><div id=out></div><script>" + read + @"
            document.getElementById('out').setAttribute('data-r', all());
        </script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!.Split(" | "), document.GetAttribute(document.GetElement("out")!, "data-r")!.Split(" | "));
    }

    // An element's own attribute changed together with its children: the boxes of its children are made again, and the element's own is still restyled.
    [Fact]
    public async Task AnElementWhoseStyleAndChildrenChangedTogether_ReadsAsAFreshLoadDoes()
    {
        const string absolute = "position: absolute; top: 0; left: 0; width: 100px; height: 100px";
        const string read = @"var r = function (e) { var b = e.getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };";
        var (reporter, _, document) = await RunAsync("<div style=\"margin: 30px 0 0 50px\"><div id=target>B</div></div><div id=out></div><script>" + read + @"
            var target = document.getElementById('target'); target.getBoundingClientRect();
            target.style.position = 'relative';
            var a = document.createElement('div'); a.id = 'a'; a.style = '" + absolute + @"'; target.appendChild(a);
            document.getElementById('out').setAttribute('data-r', r(a));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        var (fresh, _, freshDocument) = await RunAsync("<div style=\"margin: 30px 0 0 50px\"><div id=target style=\"position: relative\">B<div id=a style=\"" + absolute + "\"></div></div></div><div id=out></div><script>" + read + @"
            document.getElementById('out').setAttribute('data-r', r(document.getElementById('a')));
        </script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    // An IntersectionObserver reports each target when it is observed and again when it crosses a threshold, from the layout the page has.
    [Fact]
    public async Task AnIntersectionObserver_ReportsATargetInViewAndOneBelowItAndThenTheOneThatMovesIn()
    {
        var (reporter, _, document) = await RunAsync(@"<div id=near style=""position: absolute; top: 10px; left: 10px; width: 50px; height: 50px""></div>
            <div id=far style=""position: absolute; top: 5000px; left: 10px; width: 50px; height: 50px""></div><div id=out></div><script>
            var seen = [];
            var observer = new IntersectionObserver(function (entries) {
                entries.forEach(function (e) { seen.push(e.target.id + ':' + e.isIntersecting + ':' + e.intersectionRatio); });
                document.getElementById('out').setAttribute('data-r', seen.join(' '));
            });
            observer.observe(document.getElementById('near'));
            observer.observe(document.getElementById('far'));
            setTimeout(function () { document.getElementById('far').style.top = '100px'; }, 1000);
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("near:true:1 far:false:0 far:true:1", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Fact]
    public async Task AResizeObserver_ReportsTheSizeOfATargetAndAgainWhenItChanges()
    {
        var (reporter, _, document) = await RunAsync(@"<div id=box style=""width: 120px; height: 40px""></div><div id=out></div><script>
            var seen = [];
            new ResizeObserver(function (entries) {
                entries.forEach(function (e) { seen.push(Math.round(e.contentRect.width) + 'x' + Math.round(e.contentRect.height)); });
                document.getElementById('out').setAttribute('data-r', seen.join(' '));
            }).observe(document.getElementById('box'));
            setTimeout(function () { document.getElementById('box').style.width = '60px'; }, 1000);
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("120x40 60x40", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    // What a page asks of its window and document before it decides what to do: the screen, the domain, the cookies it set.
    [Fact]
    public async Task TheWindowHasAScreen_TheDocumentADomain_AndCookiesThatAreReadBack()
    {
        var (reporter, _, document) = await RunAsync(@"<div id=out></div><script>
            document.cookie = 'a=1; path=/';
            document.cookie = 'b=two';
            document.cookie = 'c=3; max-age=0';
            document.cookie = 'a=4';
            document.getElementById('out').setAttribute('data-r', [typeof screen.width, screen.colorDepth, document.domain, document.cookie].join('|'));
        </script>", head: "<base href=\"https://www.example.com/page\">");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("number|24|www.example.com|a=4; b=two", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    // The window and the screen are the viewport the host laid the page out for, in CSS pixels (a point is 4/3 of one).
    [Fact]
    public async Task TheWindowAndTheScreen_AreTheViewportTheHostLaidThePageOutFor()
    {
        var reporter = new Reporter();
        var context0 = await TestDocument.NewContextAsync();
        var (_, document) = await TestDocument.LoadAsync(
            TestDocument.Wrap("<div id=out></div><script>document.getElementById('out').setAttribute('data-r', [innerWidth, innerHeight, outerWidth, screen.width, screen.height, screen.availWidth].join(','));</script>"),
            new HtmlDocumentOptions { MediaType = MediaType.Screen, PageWidthPoints = 300, ViewportHeightPoints = 150, ScriptHost = reporter.Host(), MeasuringCanvasFactory = () => context0.CreateCanvas(1, 1) });
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("400,200,400,400,200,400", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    // An iframe's window is an event target that knows its parent: what the ad and consent scripts of a page rely on.
    [Fact]
    public async Task AnIframesWindow_IsAnEventTargetThatKnowsItsParentAndGetsItsMessages()
    {
        var (reporter, _, document) = await RunAsync(@"<iframe id=f name=ad width=200 height=100></iframe><div id=out></div><script>
            var w = document.getElementById('f').contentWindow, seen = [];
            w.addEventListener('message', function (e) { seen.push(e.data); document.getElementById('out').setAttribute('data-r', [typeof w.addEventListener, w.parent === window, w.top === window, w.name, w.frameElement.id, w.innerWidth, seen.join(',')].join('|')); });
            w.postMessage('hello', '*');
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("function|true|true|ad|f|200|hello", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Fact]
    public async Task ChildListWrites_ThatChangeWhatAHasRuleMatches_ReadBackAsAFreshLoadWould()
    {
        const string extra = "<style>.card:has(> .x) { margin-left: 30px; width: 120px }</style>";
        const string markup = "<div class=card id=t><span class=x>match</span> text</div><p id=p2>after</p>";
        var read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['pre', 'list', 'mid', 'ul', 'last', 't', 'p2'];";
        var (reporter, _, document) = await RunAsync(extra + RebuildSheet + RebuildFirst + "<div id=out></div><script>" + read
            + "document.getElementById('list').innerHTML = '" + markup + "'; document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(extra + RebuildSheet
            + "<div id=pre>before</div><div id=list>" + markup + "</div><div id=mid>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div><div id=out></div><script>" + read
            + "document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Theory]
    [InlineData("head")]
    [InlineData("body")]
    public async Task StyleSheetWrites_CollectTheSheetsAgain_AndReadBackAsAFreshLoadWould(string where)
    {
        const string read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['a', 'b', 'c', 'd', 'last'];";
        const string body = "<div id=a class=a>first</div><div id=b class=b>second block of text</div><p id=c class=c>third paragraph of some text</p><div id=d>fourth</div><div id=last>last</div><div id=out></div>";
        var (reporter, _, document) = await RunAsync("<style id=s1>.a { width: 100px } .c { color: red }</style>" + body + "<script>" + read + @"
            var first = ids.map(r).join(' | ');
            var s = document.createElement('style');
            s.textContent = '.b { width: 220px; margin-left: 10px } .c { margin-top: 12px; width: 150px }';
            document." + where + @".appendChild(s);
            var second = ids.map(r).join(' | ');
            document.getElementById('s1').textContent = '.a { width: 60px; height: 30px } .d { color: blue }';
            document.getElementById('d').className = 'd';
            document.getElementById('out').setAttribute('data-r', first + ' || ' + second + ' || ' + ids.map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync("<style>.a { width: 60px; height: 30px } .d { color: blue }</style>"
            + body.Replace("<div id=d>", "<div id=d class=d>") + "<style>.b { width: 220px; margin-left: 10px } .c { margin-top: 12px; width: 150px }</style><script>" + read
            + "document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        var written = document.GetAttribute(document.GetElement("out")!, "data-r")!;
        Assert.EndsWith(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!, written);
        var pending = string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text));
        Assert.Contains("loaded the document again 1 times", pending);
    }

    [Fact]
    public async Task ShadowTreeWrites_RemakeTheBoxesOfTheBlock_AndReadBackAsAFreshLoadWould()
    {
        const string shadow = "<style>:host { display: block; width: 150px; border: 2px solid } p { color: red; margin: 7px } ::slotted(span) { font-size: 22px }</style><p id=in>shadow text that is long enough to wrap in the host</p><slot></slot>";
        const string read = @"var r = function (el) { var b = el.getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var g = function (id) { return document.getElementById(id); };
            var all = function () { return [g('pre'), g('list'), g('mid'), g('t'), g('l'), g('t').shadowRoot.getElementById('in'), g('last')].map(r).join(' | '); };";
        var (reporter, _, document) = await RunAsync(RebuildSheet + RebuildFirst + "<div id=out></div><script>" + read + @"
            var host = document.createElement('div'); host.id = 't';
            var root = host.attachShadow({ mode: 'open' });
            root.innerHTML = '" + shadow + @"';
            host.innerHTML = '<span id=l>light child</span>';
            g('list').appendChild(host);
            document.getElementById('out').setAttribute('data-r', all());
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(RebuildSheet
            + "<div id=pre>before</div><div id=list><p id=old>old paragraph</p><div id=t><template shadowrootmode=open>" + shadow + "</template><span id=l>light child</span></div></div><div id=mid>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div><div id=out></div><script>"
            + read + "document.getElementById('out').setAttribute('data-r', all());</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
        Assert.Contains("loaded the document again 1 times", string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text)));
    }

    [Fact]
    public async Task DisplayToggles_AndFormAndHostChanges_ReadBackAsAFreshLoadWould()
    {
        const string sheet = "<style>.gone { display: none } #card { width: 160px } p { margin: 3px 0 }</style>";
        var ids = "['a', 'b', 'c', 'f', 'i', 'im', 'card', 'lc', 'last']";
        const string read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };";
        var shadow = "<style>p { color: red; margin: 5px }</style><p>in the shadow</p><slot></slot>";
        var (reporter, _, document) = await RunAsync(sheet
            + "<div id=a>first</div><div id=b>second block of text</div><p id=c>third</p><form id=f><input id=i value=a> <img id=im src=\"" + TinyPng + "\" width=10 height=10></form>"
            + "<div id=card><template shadowrootmode=open>" + shadow + "</template><span id=lc>light</span></div><div id=last>last</div><div id=out></div><script>" + read + @"
            var ids = " + ids + @";
            document.getElementById('b').classList.add('gone');
            var s1 = ids.filter(function (i) { return i != 'b'; }).map(r).join(' | ');
            document.getElementById('b').style.display = 'block';
            document.getElementById('b').classList.remove('gone');
            document.getElementById('a').style.display = 'none';
            var s2 = ids.filter(function (i) { return i != 'a'; }).map(r).join(' | ');
            document.getElementById('a').style.display = '';
            document.getElementById('i').setAttribute('size', '30');
            document.getElementById('im').setAttribute('width', '40');
            var lc = document.createElement('b'); lc.textContent = 'more light content in the host'; document.getElementById('card').appendChild(lc);
            document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(sheet
            + "<div id=a>first</div><div id=b style=\"display:block\">second block of text</div><p id=c>third</p><form id=f><input id=i value=a size=30> <img id=im src=\"" + TinyPng + "\" width=40 height=10></form>"
            + "<div id=card><template shadowrootmode=open>" + shadow + "</template><span id=lc>light</span><b>more light content in the host</b></div><div id=last>last</div><div id=out></div><script>" + read
            + "document.getElementById('out').setAttribute('data-r', " + ids + ".map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
        Assert.Contains("loaded the document again 1 times", string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text)));
    }

    [Fact]
    public async Task CellTextDirAndLangWrites_ReadBackAsAFreshLoadWould()
    {
        const string sheet = "<style>td { padding: 2px } #w { width: 120px }</style>";
        const string read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['tbl', 'c1', 'c2', 'w', 'after'];";
        var (reporter, _, document) = await RunAsync(sheet + "<table id=tbl><tr><td id=c1>one</td><td id=c2>two</td></tr></table><div id=w>a some text to wrap in the box</div><div id=after>after</div><div id=out></div><script>" + read + @"
            var first = ids.map(r).join(' | ');
            document.getElementById('c1').textContent = 'a much longer cell of text';
            var second = ids.map(r).join(' | ');
            document.getElementById('w').setAttribute('dir', 'rtl');
            document.getElementById('after').setAttribute('lang', 'de');
            document.getElementById('out').setAttribute('data-r', first + ' || ' + second + ' || ' + ids.map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(sheet + "<table id=tbl><tr><td id=c1>a much longer cell of text</td><td id=c2>two</td></tr></table><div id=w dir=rtl>a some text to wrap in the box</div><div id=after lang=de>after</div><div id=out></div><script>" + read
            + "document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        var written = document.GetAttribute(document.GetElement("out")!, "data-r")!;
        Assert.EndsWith(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!, written);
        var pending = string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text));
        Assert.Contains("loaded the document again 1 times", pending);
    }

    [Theory]
    [InlineData("", "<table><tr><td id=t>cell</td></tr></table><p id=p2>after the table</p>")]
    [InlineData("", "<svg width=40 height=30 id=t></svg><p id=p2>after the graphic</p>")]
    [InlineData("", "<p id=t>a <q>quote</q> in a paragraph</p><p id=p2>second</p>")]
    [InlineData("<style>#list p::before { content: counter(c); counter-increment: c }</style>", "<p id=t>one</p><p id=p2>two</p>")]
    [InlineData("<style>#list:empty { height: 50px }</style>", "<p id=t>one</p><p id=p2>two</p>")]
    [InlineData("<style>p:first-letter { font-size: 2em }</style>", "<p id=t>one</p><p id=p2>two</p>")]
    [InlineData("", "<p id=t dir=rtl>one two</p><p id=p2 dir=auto>two</p>")]
    public async Task ChildListWrites_TheBlockIsNotPlainEnoughFor_LoadTheCopyAgainAndReadBackAsAFreshLoadWould(string extra, string markup)
    {
        var read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['pre', 'list', 'mid', 'ul', 'last', 't', 'p2'];";
        var (reporter, _, document) = await RunAsync(extra + RebuildSheet + RebuildFirst + "<div id=out></div><script>" + read
            + "var m = document.getElementById('mid').getBoundingClientRect().top; document.getElementById('list').innerHTML = '" + markup.Replace("'", "\\'")
            + @"'; document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(extra + RebuildSheet
            + "<div id=pre>before</div><div id=list>" + markup + "</div><div id=mid>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div><div id=out></div><script>" + read
            + "document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Theory]
    [InlineData("<span id=t>inline <div id=p2>block in inline</div> tail</span>")]
    [InlineData("text directly <b id=t>bold</b> <i>it</i> more <br> text<hr><p id=p2>x</p>")]
    [InlineData("<ul id=t><li>a<ul><li>nested</li></ul></li><li>b</li></ul><p id=p2>after</p>")]
    [InlineData("   <p id=t>  leading   spaces   </p>  <p id=p2>x</p>  ")]
    [InlineData("<div id=t style=\"float:left;width:50px\">float</div><p id=p2>text wraps around the float for a while and a while more</p>")]
    [InlineData("<div id=t style=\"position:absolute;top:5px;left:5px\">abs</div><p id=p2>x</p>")]
    [InlineData("<p id=t style=\"display:flex\"><span>a</span><span>b</span></p><p id=p2>x</p>")]
    [InlineData("<p id=t style=\"display:inline-block;width:100px\">inline block</p> and <span id=p2>text</span>")]
    [InlineData("<p id=t>one</p><!-- a comment --><p id=p2>two</p>")]
    public async Task ChildListWrites_ThatAreRemade_ReadBackAsAFreshLoadWould(string markup)
    {
        var read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['pre', 'list', 'mid', 'ul', 'last', 't', 'p2'];";
        var (reporter, _, document) = await RunAsync(RebuildSheet + RebuildFirst + "<div id=out></div><script>" + read
            + "var m = document.getElementById('mid').getBoundingClientRect().top; document.getElementById('list').innerHTML = '" + markup.Replace("'", "\\'")
            + @"'; document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(RebuildSheet
            + "<div id=pre>before</div><div id=list>" + markup + "</div><div id=mid>middle</div><ul id=ul><li id=l1>one</li></ul><div id=last>last</div><div id=out></div><script>" + read
            + "document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        Assert.Equal(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r"), document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Fact]
    public async Task AttributeWrites_AndInlineTextWrites_ReadBackAsAFreshLoadWould()
    {
        const string sheet = "<style>[data-wide] { width: 240px } #moved { margin-left: 30px } p { margin: 3px 0 } b { font-size: 20px }</style>";
        const string read = @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = ['a', 'p1', 'bold', 'p2', 'last'];";
        var (reporter, _, document) = await RunAsync(sheet + "<div id=a>box</div><p id=p1>some text <b id=bold>bold</b> and more text after it</p><p id=p2>second</p><div id=last>last</div><div id=out></div><script>" + read + @"
            var first = ids.map(r).join(' | ');
            document.getElementById('a').setAttribute('data-wide', '');
            document.getElementById('p2').id = 'moved';
            var second = ids.map(function (i) { return i == 'p2' ? r('moved') : r(i); }).join(' | ');
            document.getElementById('bold').textContent = 'a much longer bold run';
            document.getElementById('moved').id = 'p2';
            document.getElementById('out').setAttribute('data-r', first + ' || ' + second + ' || ' + ids.map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(sheet + "<div id=a data-wide>box</div><p id=p1>some text <b id=bold>a much longer bold run</b> and more text after it</p><p id=p2>second</p><div id=last>last</div><div id=out></div><script>" + read
            + "document.getElementById('out').setAttribute('data-r', ids.map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        var written = document.GetAttribute(document.GetElement("out")!, "data-r")!;
        Assert.EndsWith(freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!, written);
        var pending = string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text));
        Assert.Contains("loaded the document again 1 times", pending);
    }

    [Fact]
    public async Task ChildListWrites_RemakeTheBoxesOfTheBlock_AndReadBackAsAFreshLoadWould()
    {
        var (reporter, _, document) = await RunAsync(RebuildSheet + RebuildFirst + "<div id=out></div><script>"
            + @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            var ids = " + RebuildIds + @";
            var first = ids.map(r).join(' | ');
            document.getElementById('list').innerHTML = '<p class=big id=a>a larger paragraph of text that wraps inside the list box because it is long</p><p id=b>second <b>bold</b> and <i>italic</i> text</p><div id=c><span id=d>x</span><br>y</div>';
            var second = ids.map(r).join(' | ') + ' ' + r('a') + ' ' + r('b') + ' ' + r('c');
            document.getElementById('ul').innerHTML = '<li id=m1>one</li><li id=m2>two two two</li><li id=m3>three</li>';
            var p = document.createElement('p'); p.id = 'e'; p.textContent = 'appended';
            document.getElementById('list').appendChild(p);
            document.getElementById('out').setAttribute('data-r', first + ' || ' + second + ' || ' + ids.concat(['a', 'b', 'c', 'd', 'e', 'm1', 'm2', 'm3']).map(r).join(' | '));
        </script>");
        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));

        var (fresh, _, freshDocument) = await RunAsync(RebuildSheet
            + "<div id=pre>before</div><div id=list><p class=big id=a>a larger paragraph of text that wraps inside the list box because it is long</p><p id=b>second <b>bold</b> and <i>italic</i> text</p><div id=c><span id=d>x</span><br>y</div><p id=e>appended</p></div><div id=mid>middle</div><ul id=ul><li id=m1>one</li><li id=m2>two two two</li><li id=m3>three</li></ul><div id=last>last</div><div id=out></div><script>"
            + @"var r = function (id) { var b = document.getElementById(id).getBoundingClientRect(); return [b.left, b.top, b.width, b.height].map(Math.round).join(','); };
            document.getElementById('out').setAttribute('data-r', " + RebuildIds + @".concat(['a', 'b', 'c', 'd', 'e', 'm1', 'm2', 'm3']).map(r).join(' | '));</script>");
        Assert.True(fresh.Errors.Count == 0, string.Join(" / ", fresh.Errors));

        var written = document.GetAttribute(document.GetElement("out")!, "data-r")!;
        var expected = freshDocument.GetAttribute(freshDocument.GetElement("out")!, "data-r")!;
        Assert.EndsWith(expected, written);
        var pending = string.Join(" ", reporter.Logger.Entries.Where(e => e.Id == ScriptLogEvents.PendingWork).Select(e => e.Text));
        Assert.Contains("loaded the document again 1 times", pending);
    }

    [Fact]
    public async Task TextWrites_ThatAddElementsOrNonAsciiText_LoadTheCopyAgain()
    {
        var (reporter, _, document) = await RunAsync(TextSheet + "<div id=box>short</div><div id=below>below</div><div id=out></div><script>"
            + @"var t = document.getElementById('below').getBoundingClientRect().top;
            document.getElementById('box').innerHTML = 'one<br>two<br>three';
            var u = document.getElementById('below').getBoundingClientRect().top;
            document.getElementById('box').textContent = 'עברית עברית';
            var v = document.getElementById('below').getBoundingClientRect().top;
            document.getElementById('out').setAttribute('data-r', (u > t) + '|' + (v < u));</script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("true|true", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Fact]
    public async Task ClassWrites_ThatARuleOnAPseudoElementReads_LoadTheCopyAgain()
    {
        var (reporter, _, document) = await RunAsync("<style>.gen::before { content: 'generated text '; display: block; height: 30px }</style><div id=a>box</div><div id=b>after</div><div id=out></div><script>"
            + @"var t = document.getElementById('b').getBoundingClientRect().top;
            document.getElementById('a').className = 'gen';
            var u = document.getElementById('b').getBoundingClientRect().top;
            document.getElementById('out').setAttribute('data-r', (u - t > 29) + '');</script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("true", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Fact]
    public async Task StyleWrites_ThatChangeWhatBoxesThereAre_LoadTheCopyAgain()
    {
        // display, position and float build boxes: the copy is made again, and the answers are the ones a fresh load gives.
        var (reporter, _, document) = await RunAsync(StyleWriteSheet + StyleWriteBody + @"<script>
            var before = document.getElementById('s').getBoundingClientRect().width;
            document.getElementById('s').style.display = 'block';
            document.getElementById('a').style.position = 'absolute';
            var s = document.getElementById('s').getBoundingClientRect(), a = document.getElementById('a').getBoundingClientRect();
            document.getElementById('out').setAttribute('data-r', [Math.round(before) > 0, Math.round(s.width), Math.round(a.top)].join('|'));
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.StartsWith("true|200|", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }

    [Fact]
    public async Task InnerHtml_OfATablePart_ParsesItsCellsAndRows()
    {
        var (reporter, _, document) = await RunAsync(@"<table><tbody id=b></tbody></table><table><tr id=r></tr></table><script>
            document.getElementById('b').innerHTML = '<tr><td id=c1>one</td><td>two</td></tr>';
            document.getElementById('r').innerHTML = '<td id=c2>x</td>';
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.NotNull(document.GetElement("c1"));
        Assert.NotNull(document.GetElement("c2"));
    }

    [Fact]
    public async Task LayoutReads_AreRightWhenThePageHasNoscriptContentBeforeTheElement()
    {
        var (reporter, _, document) = await RunAsync(@"<noscript><p>fallback</p><p>more</p></noscript><div id=a style='width:90px;height:10px'></div><div id=out></div><script>
            document.getElementById('out').setAttribute('data-w', String(document.getElementById('a').getBoundingClientRect().width));
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("90", document.GetAttribute(document.GetElement("out")!, "data-w"));
    }

    [Fact]
    public async Task MicrotasksQueuedInsideATimerCallback_RunBeforeThePageSettles()
    {
        var (reporter, _, document) = await RunAsync(@"<div id=t></div><script>
            setTimeout(function () {
                queueMicrotask(function () { document.getElementById('t').setAttribute('data-a', 'queue'); });
                Promise.resolve().then(function () { document.getElementById('t').setAttribute('data-b', 'promise'); });
            }, 10);
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        var t = document.GetElement("t")!;
        Assert.Equal("queue", document.GetAttribute(t, "data-a"));
        Assert.Equal("promise", document.GetAttribute(t, "data-b"));
    }

    [Fact]
    public async Task BoundFunctions_AndInterfaces_BehaveLikeABrowsers()
    {
        var (reporter, _, document) = await RunAsync(@"<div id=d></div><iframe id=f></iframe><div id=out></div><script>
            var hits = 0;
            var bound = function (a, e) { hits += a; }.bind(null, 5);
            var d = document.getElementById('d');
            d.addEventListener('click', bound);
            d.dispatchEvent(new Event('click'));
            document.getElementById('out').setAttribute('data-r', [hits, d instanceof HTMLDivElement, d instanceof HTMLIFrameElement,
                document.getElementById('f') instanceof HTMLIFrameElement, d instanceof Element, d instanceof Node, d instanceof EventTarget,
                document instanceof Document].join(','));
        </script>");

        Assert.True(reporter.Errors.Count == 0, string.Join(" / ", reporter.Errors));
        Assert.Equal("5,true,false,true,true,true,true,true", document.GetAttribute(document.GetElement("out")!, "data-r"));
    }
}
