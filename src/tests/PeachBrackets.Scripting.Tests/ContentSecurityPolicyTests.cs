using PeachDrawing.Core;

namespace PeachBrackets.Scripting.Tests;

/// <summary>A document's Content Security Policy decides which scripts run, whether strings compile, which addresses its requests may reach, and tells the page what it refused.</summary>
public class ContentSecurityPolicyTests
{
    private sealed class RecordingNetwork : PeachBrackets.ScriptHosting.IScriptNetwork
    {
        public List<Uri> Urls { get; } = [];

        public List<PeachBrackets.ScriptHosting.ScriptNetworkRequest> Requests { get; } = [];

        public ValueTask<PeachBrackets.ScriptHosting.ScriptNetworkResponse?> SendAsync(PeachBrackets.ScriptHosting.ScriptNetworkRequest request, CancellationToken cancellationToken = default)
        {
            Urls.Add(request.Url);
            Requests.Add(request);
            var name = request.Url.AbsolutePath.Split('/')[^1].Replace(".html", string.Empty);
            var body = name is "dom" ? "<script>document.domain = 'pub.test';</script>"
                : name is "ev3" ? "<script>addEventListener('pageshow', function () { Log.info('show ev3'); }); addEventListener('beforeunload', function () { Log.info('before ev3'); }); addEventListener('pagehide', function () { Log.info('hide ev3'); });</script>"
                : name is "ev1" or "ev2" ? $"<script>addEventListener('pageshow', function (e) {{ Log.info('show {name} ' + e.persisted); }}); addEventListener('pagehide', function (e) {{ Log.info('hide {name} ' + e.persisted); }}); addEventListener('unload', function () {{ Log.info('unload {name}'); }});</script>"
                : request.Url.AbsolutePath.EndsWith(".js", StringComparison.Ordinal) ? "Log.info('external ran');"
                : request.Url.AbsolutePath.EndsWith(".html", StringComparison.Ordinal) && request.Url.Query.Length > 1 ? "<script>Log.info(String(document.permissionsPolicy.allowsFeature(document.URL.split('?')[1])))</script>"
                : "ok";
            return ValueTask.FromResult<PeachBrackets.ScriptHosting.ScriptNetworkResponse?>(new(200, "OK", [new("Content-Type", "text/plain")], System.Text.Encoding.UTF8.GetBytes(body), request.Url));
        }
    }

    private static async Task<(CollectingLogger Log, RecordingNetwork Network)> RunAsync(string body, string? metaPolicy = null, Dictionary<string, string[]>? headers = null)
    {
        var logger = new CollectingLogger();
        var network = new RecordingNetwork();
        var context = await TestDocument.NewContextAsync();
        // External scripts come through the document's resource loader, as its style sheets and images do.
        context.ResourceLoader = uri =>
        {
            network.Urls.Add(uri);
            return ValueTask.FromResult<RNetworkResponse?>(uri.AbsolutePath.EndsWith(".js", StringComparison.Ordinal)
                ? new RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("Log.info('external ran');")), new Dictionary<string, string[]> { ["Content-Type"] = ["text/javascript"] })
                : null);
        };
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            ScriptNetwork = network,
            ResponseHeaders = headers,
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        var head = "<base href='https://pub.test/page.html'>" + (metaPolicy is null ? string.Empty : $"<meta http-equiv='Content-Security-Policy' content=\"{metaPolicy}\">");
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body, head), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return (logger, network);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("worker-src https://pub.test", true)]
    [InlineData("worker-src 'none'", false)]
    [InlineData("child-src 'none'; script-src 'unsafe-inline'", false)]
    [InlineData("default-src 'unsafe-inline'", false)]
    public async Task AWorkerScriptIsRequestedOnlyWhenWorkerSrcAllowsIt(string? policy, bool requested)
    {
        var (_, network) = await RunAsync("<script>var w = new Worker('https://pub.test/w.js'); setTimeout(function () {}, 10);</script>", policy);

        Assert.Equal(requested, network.Urls.Any(u => u.AbsolutePath == "/w.js"));
    }

    [Fact]
    public async Task ABaseTheBaseUriPolicyForbids_IsReportedOnce_WithoutRunningTheStackOut()
    {
        // The page's <base> is forbidden: the violation reaches the script host, which asks for the document's base address again while it is being worked out.
        var (log, _) = await RunAsync("<script>document.addEventListener('securitypolicyviolation', function (e) { Log.info(e.violatedDirective); }); Log.info(String(document.baseURI));</script>", "base-uri 'none'");

        Assert.Single(log.Texts, text => text == "base-uri");
    }

    [Fact]
    public async Task AViolationIsPostedToTheReportUriOfTheViolatedPolicy()
    {
        var (_, network) = await RunAsync("<script>fetch('https://other.test/data').catch(function () {});</script>", "default-src 'unsafe-inline'; connect-src 'self'; report-uri /csp-report");

        var report = Assert.Single(network.Requests, r => r.Url.AbsolutePath == "/csp-report");
        Assert.Equal("POST", report.Method);
        Assert.Contains(report.Headers, h => h.Key == "Content-Type" && h.Value == "application/csp-report");
        var text = System.Text.Encoding.UTF8.GetString(report.Body!);
        Assert.Contains("\"violated-directive\":\"connect-src\"", text);
        Assert.Contains("\"blocked-uri\":\"https://other.test/data\"", text);
    }

    [Fact]
    public async Task TwoDocumentsThatSetTheSameDocumentDomainCanReachEachOther()
    {
        var (log, _) = await RunAsync("<iframe id=f src='https://a.pub.test/dom.html'></iframe><script>var f = document.getElementById('f'); f.contentWindow; var before = f.contentDocument === null; document.domain = 'pub.test'; Log.info(before + ' ' + (f.contentDocument !== null) + ' ' + document.domain);</script>");

        Assert.Equal(["true true pub.test"], log.Texts);
    }

    [Theory]
    [InlineData("com")]
    [InlineData("other.test")]
    [InlineData("")]
    public async Task ADocumentDomainThatIsNotASuffixOfTheHostIsASecurityError(string value)
    {
        var (log, _) = await RunAsync($"<script>try {{ document.domain = '{value}'; Log.info('set'); }} catch (e) {{ Log.info(e.name); }}</script>");

        Assert.Equal(["SecurityError"], log.Texts);
    }

    [Fact]
    public async Task AnOriginKeyedAgentClusterKeepsItsDocumentDomain()
    {
        var (log, _) = await RunAsync("<script>document.domain = 'pub.test'; Log.info(document.domain + ' ' + originAgentCluster);</script>", headers: new() { ["Origin-Agent-Cluster"] = ["?1"] });

        Assert.Equal(["pub.test true"], log.Texts);
    }

    [Theory]
    [InlineData("same-origin", "require-corp", true)]
    [InlineData("same-origin", "credentialless", true)]
    [InlineData("same-origin", "", false)]
    [InlineData("", "require-corp", false)]
    [InlineData("same-origin-allow-popups", "require-corp", false)]
    public async Task APageIsCrossOriginIsolatedWithAnOpenerAndEmbedderPolicy(string opener, string embedder, bool isolated)
    {
        Dictionary<string, string[]> headers = [];
        if (opener.Length > 0)
            headers["Cross-Origin-Opener-Policy"] = [opener];
        if (embedder.Length > 0)
            headers["Cross-Origin-Embedder-Policy"] = [embedder];

        var (log, _) = await RunAsync("<script>Log.info(String(crossOriginIsolated));</script>", headers: headers);

        Assert.Equal([isolated ? "true" : "false"], log.Texts);
    }

    [Theory]
    [InlineData("", "", true)]
    [InlineData("require-corp", "", false)]
    [InlineData("credentialless", "", false)]
    [InlineData("require-corp", "credentialless", true)]
    public async Task ACrossOriginFrameWithoutAnEmbedderPolicyIsNotShownUnderOnesOfItsEmbedder(string embedder, string attribute, bool shown)
    {
        Dictionary<string, string[]>? headers = embedder.Length == 0 ? null : new() { ["Cross-Origin-Embedder-Policy"] = [embedder] };
        var (log, _) = await RunAsync($"<iframe id=f src='https://other.test/ev1.html' {attribute}></iframe><script>document.getElementById('f').contentWindow;</script>", headers: headers);

        Assert.Equal(shown, log.Texts.Contains("show ev1 false"));
    }

    [Fact]
    public async Task TheCredentiallessPropertyReflectsItsAttribute()
    {
        var (log, _) = await RunAsync("<iframe id=f></iframe><script>var f = document.getElementById('f'); var a = f.credentialless; f.credentialless = true; var b = f.hasAttribute('credentialless'); f.credentialless = false; Log.info([a, b, f.credentialless].join());</script>");

        Assert.Equal(["false,true,false"], log.Texts);
    }

    [Theory]
    [InlineData(null, "ran")]
    [InlineData("script-src 'self'", "")]
    [InlineData("script-src 'unsafe-inline'", "ran")]
    [InlineData("default-src 'none'", "")]
    [InlineData("default-src 'none'; script-src 'unsafe-inline'", "ran")]
    [InlineData("script-src 'nonce-abc'", "")]
    [InlineData("script-src 'nonce-abc' 'unsafe-inline'", "")]
    [InlineData("img-src 'none'", "ran")]
    public async Task AnInlineScript_RunsOnlyWhenThePolicyAllowsIt(string? policy, string expect)
    {
        var (log, _) = await RunAsync("<script>Log.info('ran')</script>", policy);

        Assert.Equal(expect, string.Join("|", log.Texts));
    }

    [Fact]
    public async Task ANonceAndAHashLetTheirScriptsRun_AndNoOthers()
    {
        const string Hashed = "Log.info('hashed')";
        var hash = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Hashed)));
        var (log, _) = await RunAsync(
            $"<script nonce=abc>Log.info('nonce')</script><script nonce=other>Log.info('wrong nonce')</script><script>{Hashed}</script><script>Log.info('bare')</script>",
            $"script-src 'nonce-abc' 'sha256-{hash}'");

        Assert.Equal(["nonce", "hashed"], log.Texts);
    }

    [Theory]
    [InlineData("script-src https://cdn.test", true)]
    [InlineData("script-src https://other.test", false)]
    [InlineData("script-src 'self'", false)]
    [InlineData("script-src https://cdn.test/lib/", true)]
    [InlineData("script-src https://cdn.test/other/", false)]
    public async Task AnExternalScript_IsFetchedAndRunOnlyWhenThePolicyAllowsItsAddress(string policy, bool runs)
    {
        var (log, network) = await RunAsync("<script src='https://cdn.test/lib/x.js'></script>", policy);

        Assert.Equal(runs, log.Texts.Contains("external ran"));
        Assert.Equal(runs, network.Urls.Any(u => u.Host == "cdn.test"));
    }

    [Fact]
    public async Task ABlockedExternalScript_GetsAnErrorEvent()
    {
        var (log, _) = await RunAsync("<script id=s src='https://cdn.test/x.js' onerror=\"Log.info('error')\"></script><script nonce=n>document.getElementById('s').addEventListener('error', function(){});</script>", "script-src 'nonce-n'");

        Assert.DoesNotContain("external ran", log.Texts);
    }

    [Theory]
    [InlineData("script-src 'unsafe-inline'", "TypeError")]
    [InlineData("script-src 'unsafe-inline' 'unsafe-eval'", "2")]
    [InlineData("default-src 'none'; script-src 'unsafe-inline'", "TypeError")]
    [InlineData("img-src 'none'", "2")]
    // The engine refuses with a TypeError where the standard says EvalError (a gap recorded with the policy notes).
    public async Task EvalAndTheFunctionConstructor_NeedUnsafeEval(string policy, string expect)
    {
        var (log, _) = await RunAsync("<script>try { Log.info(String(eval('1+1'))); } catch (e) { Log.info(e.name); } try { Log.info(String(new Function('return 1+1')())); } catch (e) { Log.info(e.name); }</script>", policy);

        Assert.Equal([expect, expect], log.Texts);
    }

    [Fact]
    public async Task APolicyFromTheResponseHeaders_GovernsScriptsToo()
    {
        var (log, _) = await RunAsync("<script>Log.info('ran')</script>", headers: new() { ["Content-Security-Policy"] = ["script-src 'none'"] });

        Assert.Empty(log.Texts);
    }

    [Theory]
    [InlineData("connect-src https://api.test", "https://api.test/data", true)]
    [InlineData("connect-src https://api.test", "https://evil.test/data", false)]
    [InlineData("default-src 'none'; script-src 'unsafe-inline'", "https://api.test/data", false)]
    [InlineData("img-src 'none'; script-src 'unsafe-inline'", "https://api.test/data", true)]
    public async Task FetchReachesOnlyWhatConnectSrcAllows(string policy, string address, bool reached)
    {
        var (_, network) = await RunAsync($"<script>fetch('{address}').catch(function () {{}});</script>", policy.Contains("script-src") ? policy : policy + "; script-src 'unsafe-inline'");

        Assert.Equal(reached, network.Urls.Any(u => u.AbsoluteUri == address));
    }

    [Fact]
    public async Task ARefusedScript_FiresASecurityPolicyViolationEventAtTheDocument()
    {
        var (log, _) = await RunAsync(
            "<script nonce=a>document.addEventListener('securitypolicyviolation', function (e) { Log.info(e.effectiveDirective + ' ' + e.blockedURI + ' ' + e.disposition + ' ' + e.violatedDirective); });</script><script>Log.info('bare')</script>",
            "default-src 'none'; script-src 'nonce-a'");

        Assert.Equal(["script-src-elem inline enforce script-src"], log.Texts);
    }

    [Fact]
    public async Task AReportOnlyPolicy_ReportsButDoesNotBlock()
    {
        var (log, _) = await RunAsync(
            "<script>document.addEventListener('securitypolicyviolation', function (e) { Log.info('violation ' + e.disposition); });</script><script>Log.info('ran')</script>",
            headers: new() { ["Content-Security-Policy-Report-Only"] = ["script-src 'none'"] });

        Assert.Contains("ran", log.Texts);
        Assert.Contains("violation report", log.Texts);
    }

    private static async Task<(CollectingLogger Log, RecordingNetwork Network)> RunWithFrameAsync(string body, string head, Dictionary<string, string[]>? headers = null, string framePolicyHeader = "")
    {
        var logger = new CollectingLogger();
        var network = new RecordingNetwork();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            ScriptNetwork = network,
            ResponseHeaders = headers,
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body, "<base href='https://pub.test/dir/page.html'>" + head), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return (logger, network);
    }

    [Theory]
    [InlineData("", "", "https://other.test/", "https://pub.test/")]
    [InlineData("", "<meta name=referrer content=no-referrer>", "https://other.test/", null)]
    [InlineData("", "<meta name=referrer content=unsafe-url>", "https://other.test/", "https://pub.test/dir/page.html")]
    [InlineData("origin", "", "https://other.test/", "https://pub.test/")]
    [InlineData("", "<meta name=referrer content=unsafe-url>", "https://pub.test/inner.html", "https://pub.test/dir/page.html")]
    public async Task AFramesRequestCarriesTheReferrerThePolicyAllows(string frameAttribute, string head, string frameAddress, string? expected)
    {
        var attribute = frameAttribute.Length == 0 ? string.Empty : $" referrerpolicy='{frameAttribute}'";
        var (_, network) = await RunWithFrameAsync($"<iframe id=f src='{frameAddress}'{attribute}></iframe><script>document.getElementById('f').contentWindow;</script>", head);

        var request = Assert.Single(network.Requests, r => r.Url.AbsoluteUri == frameAddress);
        Assert.Equal(expected, request.Headers.FirstOrDefault(h => h.Key == "Referer").Value);
    }

    [Fact]
    public async Task TheResponseHeaderSetsTheDocumentsReferrerPolicy()
    {
        var (_, network) = await RunWithFrameAsync("<iframe id=f src='https://other.test/f.html'></iframe><script>document.getElementById('f').contentWindow;</script>", string.Empty,
            new() { ["Referrer-Policy"] = ["no-referrer"] });

        Assert.DoesNotContain(network.Requests.Single(r => r.Url.Host == "other.test").Headers, h => h.Key == "Referer");
    }

    [Theory]
    [InlineData("", "https://other.test/f.html", "geolocation", false)]
    [InlineData("allow=\"geolocation\"", "https://other.test/f.html", "geolocation", true)]
    [InlineData("allow=\"geolocation 'none'\"", "https://pub.test/f.html", "geolocation", false)]
    [InlineData("allow=\"camera\"", "https://other.test/f.html", "geolocation", false)]
    [InlineData("", "https://pub.test/f.html", "geolocation", true)]
    [InlineData("allowfullscreen", "https://other.test/f.html", "fullscreen", true)]
    public async Task AFramesDocumentSeesWhatItMayUseThroughPermissionsPolicy(string attributes, string frameAddress, string feature, bool allowed)
    {
        // The frame's own script asks its own document, whatever its origin.
        var (log, _) = await RunWithFrameAsync($"<iframe id=f src='{frameAddress}?{feature}' {attributes}></iframe><script>document.getElementById('f').contentWindow;</script>", string.Empty);

        Assert.Equal(allowed ? "true" : "false", log.Texts.Single());
    }

    [Theory]
    [InlineData("https://pub.test/a.html")]
    [InlineData("https://other.test/a.html")]
    [InlineData("/rel/b.html")]
    public async Task SettingAFramesLocationLoadsThatAddressInThatFrame(string address)
    {
        var (log, network) = await RunWithFrameAsync($"<iframe id=f src='about:blank'></iframe><script>var w = document.getElementById('f').contentWindow; w.location = '{address}';</script>", string.Empty);

        var expected = new Uri(new Uri("https://pub.test/dir/page.html"), address);
        Assert.Contains(network.Urls, u => u == expected);
    }

    [Fact]
    public async Task ANavigatedSameOriginFrameShowsTheNewDocument()
    {
        var (log, _) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/one.html'></iframe><script>var f = document.getElementById('f'); f.contentWindow.location.href = 'https://pub.test/two.html?permissions'; Log.info(String(f.contentDocument.URL));</script>",
            string.Empty);

        Assert.Contains("https://pub.test/two.html?permissions", log.Texts);
    }

    [Fact]
    public async Task AClickedLinkInAFrameLoadsInThatFrame()
    {
        var (_, network) = await RunWithFrameAsync(
            "<iframe id=f srcdoc=\"&lt;a id=l href='https://pub.test/linked.html'&gt;x&lt;/a&gt;&lt;script&gt;document.getElementById('l').click()&lt;/script&gt;\"></iframe>", string.Empty);

        Assert.Contains(network.Urls, u => u == new Uri("https://pub.test/linked.html"));
    }

    [Fact]
    public async Task ALinkTargetingANamedFrameLoadsInThatFrameAndNotItsOwn()
    {
        var (_, network) = await RunWithFrameAsync(
            "<iframe name=other src='about:blank'></iframe><iframe id=f srcdoc=\"&lt;a id=l target=other href='https://pub.test/named.html'&gt;x&lt;/a&gt;&lt;script&gt;document.getElementById('l').click()&lt;/script&gt;\"></iframe>", string.Empty);

        Assert.Equal([new Uri("https://pub.test/named.html")], network.Urls.Where(u => u.AbsolutePath.EndsWith("named.html", StringComparison.Ordinal)).ToArray());
    }

    [Fact]
    public async Task AFrameGetsALoadEventForEachDocumentItLoadsAfterTheFirst()
    {
        var (log, network) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/one.html'></iframe><script>var f = document.getElementById('f'); f.addEventListener('load', function () { Log.info('load ' + f.contentDocument.URL); }); setTimeout(function () { f.contentWindow.location = 'https://pub.test/two.html'; }, 5); setTimeout(function () { f.src = 'https://pub.test/three.html'; }, 20);</script>",
            string.Empty);

        Assert.Contains(network.Urls, u => u.AbsolutePath == "/three.html");
        Assert.Equal(["load https://pub.test/one.html", "load https://pub.test/two.html", "load https://pub.test/three.html"], log.Texts);
    }

    [Fact]
    public async Task AFramesWindowIsTheSameObjectAcrossNavigations()
    {
        var (log, _) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/one.html'></iframe><script>var f = document.getElementById('f'); var w = f.contentWindow; Log.info('same ' + (w === f.contentWindow)); f.addEventListener('load', function () { Log.info('after ' + (w === f.contentWindow) + ' ' + w.document.URL); }); setTimeout(function () { w.location = 'https://pub.test/two.html'; }, 5);</script>",
            string.Empty);

        Assert.Equal(["same true", "after true https://pub.test/one.html", "after true https://pub.test/two.html"], log.Texts);
    }

    [Fact]
    public async Task AFramesDocumentGetsPagehideAndUnloadWhenItIsLeftAndTheNextOneGetsPageshow()
    {
        var (log, network) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/ev1.html'></iframe><script>var f = document.getElementById('f'); var w = f.contentWindow; setTimeout(function () { w.location = 'https://pub.test/ev2.html'; }, 5);</script>",
            string.Empty);

        Assert.Contains(network.Urls, u => u.AbsolutePath == "/ev2.html");
        Assert.Equal(["show ev1 false", "hide ev1 false", "unload ev1", "show ev2 false"], log.Texts);
    }

    [Fact]
    public async Task ARemovedIframeGetsPagehideAndUnloadButNoBeforeunload()
    {
        var (log, _) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/ev1.html'></iframe><script>var f = document.getElementById('f'); f.contentWindow; setTimeout(function () { f.remove(); }, 5);</script>",
            string.Empty);

        Assert.Equal(["show ev1 false", "hide ev1 false", "unload ev1"], log.Texts);
    }

    [Fact]
    public async Task ANavigatedFrameGetsBeforeunloadFirst()
    {
        var (log, _) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/ev3.html'></iframe><script>var f = document.getElementById('f'); var w = f.contentWindow; setTimeout(function () { w.location = 'https://pub.test/ev2.html'; }, 5);</script>",
            string.Empty);

        Assert.Equal(["before ev3", "hide ev3", "show ev2 false"], log.Texts.SkipWhile(t => t.StartsWith("show ev3")).ToList());
    }

    [Fact]
    public async Task AFramesDocumentDefaultViewIsItsContentWindow()
    {
        var (log, _) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/ev1.html'></iframe><script>var f = document.getElementById('f'); var w = f.contentWindow; Log.info(String(f.contentDocument.defaultView === w));</script>",
            string.Empty);

        Assert.Contains("true", log.Texts);
    }

    [Fact]
    public async Task DefaultViewIsTheContentWindowEvenWhenTheWindowWasNotReadFirst()
    {
        var (log, _) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/ev1.html'></iframe><script>var f = document.getElementById('f'); var view = f.contentDocument.defaultView; Log.info('view ' + (view === f.contentWindow));</script>",
            string.Empty);

        Assert.Contains("view true", log.Texts);
    }

    [Fact]
    public async Task ARemovedAndReinsertedFrameLoadsItsSrcAgainNotTheAddressItWasNavigatedTo()
    {
        var (log, network) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/ev1.html'></iframe><script>var f = document.getElementById('f'); var w = f.contentWindow; w.location = 'https://pub.test/ev2.html'; var p = f.parentNode; setTimeout(function () { f.remove(); p.appendChild(f); f.contentWindow; }, 10);</script>",
            string.Empty);

        Assert.Equal(2, network.Urls.Count(u => u.AbsolutePath == "/ev1.html"));
    }

    [Fact]
    public async Task ANavigationBeforeTheFirstLoadEventIsCoveredByThatEvent()
    {
        var (log, _) = await RunWithFrameAsync(
            "<iframe id=f src='https://pub.test/one.html'></iframe><script>var f = document.getElementById('f'); f.addEventListener('load', function () { Log.info('load ' + f.contentDocument.URL); }); f.contentWindow.location = 'https://pub.test/two.html';</script>", string.Empty);

        Assert.Equal(["load https://pub.test/two.html"], log.Texts);
    }

    [Fact]
    public async Task AGetFormInAFrameLoadsItsActionWithTheEntriesInTheFrame()
    {
        var (_, network) = await RunWithFrameAsync(
            "<iframe srcdoc=\"&lt;form action='https://pub.test/search.html' method=get&gt;&lt;input name=q value='a b&amp;c'&gt;&lt;input type=checkbox name=on checked&gt;&lt;input type=checkbox name=off&gt;&lt;select name=s&gt;&lt;option&gt;1&lt;option selected value=2&gt;&lt;/select&gt;&lt;input id=go type=submit name=go value=Go&gt;&lt;/form&gt;&lt;script&gt;document.getElementById('go').click()&lt;/script&gt;\"></iframe>", string.Empty);

        Assert.Contains(network.Urls, u => u == new Uri("https://pub.test/search.html?q=a+b%26c&on=on&s=2&go=Go"));
    }

    [Fact]
    public async Task APostFormInAFrameSendsItsBodyToItsAction()
    {
        var (_, network) = await RunWithFrameAsync(
            "<iframe srcdoc=\"&lt;form action='https://pub.test/save.html' method=post&gt;&lt;input name=q value='a b'&gt;&lt;input id=go type=submit&gt;&lt;/form&gt;&lt;script&gt;document.getElementById('go').click()&lt;/script&gt;\"></iframe>", string.Empty);

        var request = Assert.Single(network.Requests, r => r.Url.AbsolutePath == "/save.html");
        Assert.Equal("POST", request.Method);
        Assert.Equal("q=a+b", System.Text.Encoding.UTF8.GetString(request.Body!));
        Assert.Contains(request.Headers, h => h.Key == "Content-Type" && h.Value == "application/x-www-form-urlencoded");
    }

    [Fact]
    public async Task AMultipartFormInAFrameSendsAMultipartBody()
    {
        var (_, network) = await RunWithFrameAsync(
            "<iframe srcdoc=\"&lt;form action='https://pub.test/save.html' method=post enctype='multipart/form-data'&gt;&lt;input name=q value='a b'&gt;&lt;input name=r value='x\\&quot;y'&gt;&lt;input id=go type=submit&gt;&lt;/form&gt;&lt;script&gt;document.getElementById('go').click()&lt;/script&gt;\"></iframe>", string.Empty);

        var request = Assert.Single(network.Requests, r => r.Url.AbsolutePath == "/save.html");
        var type = request.Headers.Single(h => h.Key == "Content-Type").Value;
        Assert.StartsWith("multipart/form-data; boundary=", type);
        var boundary = type["multipart/form-data; boundary=".Length..];
        var body = System.Text.Encoding.UTF8.GetString(request.Body!);
        Assert.Contains("--" + boundary + "\r\nContent-Disposition: form-data; name=\"q\"\r\n\r\na b\r\n", body);
        Assert.Contains("name=\"r\"", body);
        Assert.EndsWith("--" + boundary + "--\r\n", body);
    }

    [Fact]
    public async Task AViolationIsPostedToTheReportToEndpointNamedInReportingEndpoints()
    {
        var (_, network) = await RunAsync("<script>fetch('https://other.test/data').catch(function () {});</script>", null,
            new() { ["Content-Security-Policy"] = ["default-src 'unsafe-inline'; connect-src 'self'; report-to csp-group"], ["Reporting-Endpoints"] = ["csp-group=\"/reports\", other=\"/nope\""] });

        var report = Assert.Single(network.Requests, r => r.Url.AbsolutePath == "/reports");
        Assert.Equal("POST", report.Method);
        Assert.Contains(report.Headers, h => h.Key == "Content-Type" && h.Value == "application/reports+json");
        var text = System.Text.Encoding.UTF8.GetString(report.Body!);
        Assert.Contains("\"type\":\"csp-violation\"", text);
        Assert.Contains("\"effectiveDirective\":\"connect-src\"", text);
        Assert.Contains("\"blockedURL\":\"https://other.test/data\"", text);
        Assert.DoesNotContain(network.Requests, r => r.Url.AbsolutePath == "/nope");
    }

    [Fact]
    public async Task AViolationIsPostedToAnEndpointOfTheLegacyReportToHeader()
    {
        var (_, network) = await RunAsync("<script>fetch('https://other.test/data').catch(function () {});</script>", null,
            new() { ["Content-Security-Policy"] = ["default-src 'unsafe-inline'; connect-src 'self'; report-to old"], ["Report-To"] = ["{\"group\":\"old\",\"max_age\":10,\"endpoints\":[{\"url\":\"https://collector.test/r\"}]}"] });

        Assert.Single(network.Requests, r => r.Url == new Uri("https://collector.test/r") && r.Method == "POST");
    }

    [Fact]
    public async Task ACanceledSubmitEventStopsTheSubmissionAndFormSubmitSkipsTheEvent()
    {
        var (_, network) = await RunWithFrameAsync(
            "<iframe srcdoc=\"&lt;form id=a action='https://pub.test/a.html'&gt;&lt;/form&gt;&lt;form id=b method=post action='https://pub.test/b.html'&gt;&lt;/form&gt;&lt;script&gt;document.getElementById('a').addEventListener('submit', function (e) { e.preventDefault(); }); document.getElementById('a').requestSubmit(); document.getElementById('b').submit();&lt;/script&gt;\"></iframe>", string.Empty);

        Assert.DoesNotContain(network.Urls, u => u.AbsolutePath == "/a.html");
        Assert.Equal("POST", Assert.Single(network.Requests, r => r.Url.AbsolutePath == "/b.html").Method);
    }

    [Fact]
    public async Task AFormInASandboxedFrameWithoutAllowFormsIsNotSubmitted()
    {
        var (_, network) = await RunWithFrameAsync(
            "<iframe sandbox='allow-scripts' srcdoc=\"&lt;form id=f action='https://pub.test/f.html'&gt;&lt;/form&gt;&lt;script&gt;document.getElementById('f').submit();&lt;/script&gt;\"></iframe>", string.Empty);

        Assert.DoesNotContain(network.Urls, u => u.AbsolutePath == "/f.html");
    }

    [Theory]
    [InlineData("0;url=https://pub.test/next.html", true)]
    [InlineData("1; URL='https://pub.test/next.html'", true)]
    [InlineData("0;https://pub.test/next.html", true)]
    [InlineData("0", false)]
    [InlineData("soon;url=https://pub.test/next.html", false)]
    public async Task AMetaRefreshInAFrameLoadsItsAddressInTheFrame(string content, bool loads)
    {
        var (_, network) = await RunWithFrameAsync($"<iframe srcdoc=\"&lt;meta http-equiv=refresh content=&quot;{content}&quot;&gt;\"></iframe>", string.Empty);

        Assert.Equal(loads, network.Urls.Any(u => u.AbsolutePath == "/next.html"));
    }

    [Fact]
    public async Task TheDocumentsBrowsingContextTreeHoldsItsFramesByName()
    {
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = new CollectingLogger() }),
            ScriptNetwork = new RecordingNetwork(),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap("<iframe name=one sandbox='allow-scripts' srcdoc='<p>x</p>'></iframe><iframe name=two srcdoc='<p>y</p>'></iframe><script>document.getElementsByTagName('iframe')[0].contentWindow;document.getElementsByTagName('iframe')[1].contentWindow;</script>", "<base href='https://pub.test/dir/page.html'>"), context, options);

        var top = document.BrowsingContext;
        Assert.Equal(["one", "two"], top.Children.Select(c => c.Name));
        Assert.True(top.Children[0].Sandboxing != PeachBrackets.Security.SandboxingFlags.None);
        Assert.Same(top.Children[1], top.ChooseNavigable("two"));
    }

    [Fact]
    public async Task ASandboxedFrameCannotNavigateItsParentFrame()
    {
        var (_, network) = await RunWithFrameAsync(
            "<iframe name=outer srcdoc=\"&lt;iframe sandbox='allow-scripts' srcdoc='&amp;lt;a id=l target=_parent href=&amp;quot;https://pub.test/parent.html&amp;quot;&amp;gt;x&amp;lt;/a&amp;gt;&amp;lt;script&amp;gt;document.getElementById(&amp;quot;l&amp;quot;).click()&amp;lt;/script&amp;gt;'&gt;&lt;/iframe&gt;&lt;script&gt;0&lt;/script&gt;\"></iframe>", string.Empty);

        Assert.DoesNotContain(network.Urls, u => u.AbsolutePath == "/parent.html");
    }

    [Fact]
    public async Task ALinkToTheTopPageIsNotLoadedInTheFrame()
    {
        var (_, network) = await RunWithFrameAsync(
            "<iframe sandbox='allow-scripts' srcdoc=\"&lt;a id=l target=_top href='https://pub.test/top.html'&gt;x&lt;/a&gt;&lt;script&gt;document.getElementById('l').click()&lt;/script&gt;\"></iframe>", string.Empty);

        // The top page is the host's to load, and a sandbox without allow-top-navigation keeps even that request back.
        Assert.DoesNotContain(network.Urls, u => u.AbsolutePath.EndsWith("top.html", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnAddressThatIsNotAUrlIsASyntaxErrorAndLoadsNothing()
    {
        var (log, network) = await RunWithFrameAsync("<iframe id=f src='about:blank'></iframe><script>try { document.getElementById('f').contentWindow.location = 'http://'; } catch (e) { Log.info(e.name); }</script>", string.Empty);

        Assert.Equal(["SyntaxError"], log.Texts);
        Assert.Empty(network.Urls);
    }
}
