namespace PeachBrackets.Scripting.Tests;

/// <summary>What a script may reach through an iframe: everything for a frame of its own origin, only postMessage and the windows around it for any other.</summary>
public class FrameOriginTests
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

    private const string Helpers = "function name(f) { try { return String(f()); } catch (e) { return e.name; } }";

    [Fact]
    public async Task OpeningAFramesDocument_ErasesItsHandlers_SoClosingItDoesNotRunItsOnloadAgain()
    {
        var log = await LogAsync("<iframe id=f></iframe>", @"
            var w = document.getElementById('f').contentWindow, runs = 0;
            w.onload = function () { runs++; w.document.open(); w.document.close(); };
            w.document.open(); w.document.close();
            w.onload = function () { runs++; w.document.open(); w.document.close(); };
            w.document.open(); w.document.close();
            setTimeout(function () { Log.info(String(runs)); }, 10);");
        Assert.Equal(["0"], log);
    }

    [Fact]
    public async Task AScriptThatWaitsOnPerformanceNow_Ends()
    {
        var log = await LogAsync(string.Empty, @"
            var start = performance.now(); while (performance.now() - start < 200) { }
            Log.info(String(performance.now() - start >= 200));");
        Assert.Equal(["true"], log);
    }

    [Fact]
    public async Task ASrcdocFrame_HasTheEmbeddersOriginAndItsOwnDocument()
    {
        var log = await LogAsync("<iframe id=f srcdoc='<p id=x>hi</p>'></iframe>", Helpers + @"
            var f = document.getElementById('f');
            Log.info(name(function () { return f.contentDocument.getElementById('x').textContent; }) + '|' + (f.contentWindow.document === f.contentDocument));");
        Assert.Equal(["hi|true"], log);
    }

    [Fact]
    public async Task ASandboxedFrame_IsAnOpaqueOrigin_SoItsDocumentIsNull_AndItsWindowRefusesAccess()
    {
        var log = await LogAsync("<iframe id=f sandbox srcdoc='<p>x</p>'></iframe>", Helpers + @"
            var w = document.getElementById('f').contentWindow;
            Log.info([document.getElementById('f').contentDocument === null,
                name(function () { return w.document; }),
                name(function () { return w.addEventListener; }),
                name(function () { return w.location.href; }),
                typeof w.postMessage,
                w.parent === window, w.length, w.closed].join('|'));");
        Assert.Equal(["true|SecurityError|SecurityError|SecurityError|function|true|0|false"], log);
    }

    [Fact]
    public async Task WhatAFrameThrows_IsOfTheFramesOwnRealm_WhetherWrittenOrCalled()
    {
        var log = await LogAsync("", @"
            var w = document.body.appendChild(document.createElement('iframe')).contentWindow;
            function thrown(f) { try { f(); return 'none'; } catch (e) { return [e.name, e.constructor === w.DOMException, e.constructor === DOMException].join(); } }
            Log.info(thrown(function () { w.location = 'http://['; }) + '|' + thrown(function () { w.location.assign('http://['); }));");
        Assert.Equal(["SyntaxError,true,false|SyntaxError,true,false"], log);
    }

    [Fact]
    public async Task AllowSameOrigin_KeepsAFrameReachable()
    {
        var log = await LogAsync("<iframe id=f sandbox='allow-same-origin' srcdoc='<p id=x>hi</p>'></iframe>", Helpers + @"
            var f = document.getElementById('f');
            Log.info(f.contentDocument !== null && f.contentDocument.getElementById('x').textContent);");
        Assert.Equal(["hi"], log);
    }

    [Fact]
    public async Task AFrameOfAnotherHost_IsCrossOrigin()
    {
        var log = await LogAsync("<iframe id=f src='http://b.test/page'></iframe>", Helpers + @"
            var f = document.getElementById('f');
            Log.info([f.contentDocument === null, name(function () { return f.contentWindow.document; })].join('|'));",
            "<base href='http://a.test/dir/'>");
        Assert.Equal(["true|SecurityError"], log);
    }

    [Fact]
    public async Task PostMessage_ChecksTheTargetOrigin_AndTellsTheMessageWhereItCameFrom()
    {
        var log = await LogAsync("<iframe id=f name=ad></iframe>", @"
            var w = document.getElementById('f').contentWindow, seen = [];
            w.addEventListener('message', function (e) { seen.push(e.data + '@' + (e.source === window)); });
            w.postMessage('open', '*');
            w.postMessage('other', 'http://elsewhere.test');
            try { w.postMessage('bad', 'not a url'); } catch (e) { seen.push(e.name); }
            setTimeout(function () { Log.info(seen.join(',')); }, 5);");
        Assert.Equal(["SyntaxError,open@true"], log);
    }
}

/// <summary>The scripts of an iframe run in an engine of their own and reach the page around them through bridges, as far as the origin allows.</summary>
public class FrameScriptTests
{
    private static async Task<List<string>> LogAsync(string body, string head = "")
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
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body, head), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return logger.Texts;
    }

    [Fact]
    public async Task AFramesScripts_RunInTheirOwnGlobal_AndTheParentReadsThemThroughTheWindow()
    {
        var log = await LogAsync("<iframe id=f srcdoc='<p id=x>a</p><script>var answer = 42; document.getElementById(\"x\").textContent = \"changed\"; function twice(n) { return n * 2 }</script>'></iframe>" +
            "<script>var w = document.getElementById('f').contentWindow; Log.info([w.answer, w.twice(4), typeof answer, w.document.getElementById('x').textContent, w.parent === window, w.top === window].join('|'));</script>");
        Assert.Equal(["42|8|undefined|changed|true|true"], log);
    }

    [Fact]
    public async Task AFrameCanReachTheParent_AndPostMessageDeliversWithOriginAndSource()
    {
        var log = await LogAsync("<script>var seen = []; window.addEventListener('message', function (e) { seen.push(e.data.hi + '@' + (e.source === document.getElementById('f').contentWindow)); }); setTimeout(function () { Log.info(seen.join(',') + '|' + window.fromChild); }, 50);</script>" +
            "<iframe id=f srcdoc='<script>parent.fromChild = \"yes\"; parent.postMessage({ hi: \"there\" }, \"*\");</script>'></iframe>");
        Assert.Equal(["there@true|yes"], log);
    }

    [Fact]
    public async Task ASandboxedFramesScripts_DoNotRunWithoutAllowScripts()
    {
        var log = await LogAsync("<iframe id=f sandbox srcdoc='<script>parent.ran = 1</script>'></iframe><script>setTimeout(function () { Log.info(String(window.ran)); }, 10);</script>");
        Assert.Equal(["undefined"], log);
    }
}

/// <summary>Cookies and Web Storage belong to an origin: frames of one origin share them, another origin has its own, an opaque one has none.</summary>
public class FrameStorageTests
{
    private static async Task<List<string>> LogAsync(string body, string head = "")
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
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body, head), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return logger.Texts;
    }

    [Fact]
    public async Task SameOriginFrames_ShareCookiesAndLocalAndSessionStorage()
    {
        var log = await LogAsync("<iframe id=f srcdoc='<script>document.cookie = \"a=1\"; localStorage.setItem(\"k\", \"v\"); sessionStorage.s = \"t\";</script>'></iframe>" +
            "<script>document.getElementById('f').contentWindow; Log.info([document.cookie, localStorage.getItem('k'), sessionStorage.s, localStorage.length].join('|'));</script>");
        Assert.Equal(["a=1|v|t|1"], log);
    }

    [Fact]
    public async Task AFrameOfAnotherOrigin_HasItsOwnCookiesAndStorage()
    {
        var log = await LogAsync("<iframe id=f src='http://b.test/p'></iframe><script>document.cookie = 'mine=1'; localStorage.mine = 'x'; Log.info(document.cookie + '|' + localStorage.length);</script>",
            "<base href='http://a.test/'>");
        Assert.Equal(["mine=1|1"], log);
    }

    [Fact]
    public async Task AnOpaqueOrigin_CannotReachCookiesOrStorage()
    {
        var log = await LogAsync("<iframe id=f sandbox='allow-scripts' srcdoc='<script>function n(f){try{f();return \"ok\"}catch(e){return e.name}} parent.postMessage([n(function(){return document.cookie}), n(function(){return localStorage}), n(function(){return sessionStorage})].join(\",\"), \"*\");</script>'></iframe>" +
            "<script>window.addEventListener('message', function (e) { Log.info(e.data + '|' + e.origin); });</script>");
        Assert.Equal(["SecurityError,SecurityError,SecurityError|null"], log);
    }

    [Fact]
    public async Task CookieStore_SetsGetsDeletesAndReportsChanges_AndSharesTheJarWithDocumentCookie()
    {
        var log = await LogAsync("<script>var events = [];" +
            "cookieStore.addEventListener('change', function (e) { events.push(e.changed.map(function (c) { return 'set:' + c.name; }).concat(e.deleted.map(function (c) { return 'del:' + c.name; })).join()); });" +
            "cookieStore.set('a', '1').then(function () { document.cookie = 'b=2'; return cookieStore.getAll(); }).then(function (all) {" +
            "  var names = all.map(function (c) { return c.name + '=' + c.value; }).join('&');" +
            "  return cookieStore.get('a').then(function (a) { return cookieStore.delete('a').then(function () { return cookieStore.get('a'); }).then(function (gone) {" +
            "    setTimeout(function () { Log.info([names, a.sameSite, a.path, gone, document.cookie, events.join('|')].join(';')); }, 10); }); });" +
            "});</script>");
        Assert.Equal(["a=1&b=2;strict;/;;b=2;set:a|set:b|del:a"], log);
    }
}
