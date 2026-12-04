namespace PeachBrackets.Scripting.Tests;

/// <summary><c>location</c> and <c>history</c> of the page, over the document's own session history.</summary>
public class NavigationTests
{
    private static async Task<(CollectingLogger Log, HtmlDocument Document)> RunAsync(string script)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap($"<script>{script}</script>", "<base href='https://pub.test/dir/page.html?q=1'>"), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return (logger, document);
    }

    [Fact]
    public async Task LocationReadsTheCurrentEntryOfTheHistory()
    {
        var (log, document) = await RunAsync("history.pushState({n: 1}, '', '/other/x?y=2#h'); Log.info(location.href + '|' + location.pathname + '|' + location.search + '|' + location.hash + '|' + location.origin);");
        using (document)
        {
            Assert.Equal("https://pub.test/other/x?y=2#h|/other/x|?y=2|#h|https://pub.test", log.Texts.Single());
            Assert.Equal(2, document.History.Length);
            Assert.Equal(new Uri("https://pub.test/other/x?y=2#h"), document.History.Current.Address);
        }
    }

    [Fact]
    public async Task PushStateKeepsAStateCopyAndReplaceStateReplacesIt()
    {
        var (log, document) = await RunAsync("var s = {a: [1]}; history.pushState(s, ''); s.a.push(2); Log.info(JSON.stringify(history.state) + history.length); history.replaceState('r', '', '?z'); Log.info(history.state + history.length + location.search);");
        using (document)
            Assert.Equal(["{\"a\":[1]}2", "r2?z"], log.Texts);
    }

    [Fact]
    public async Task AnAddressOfAnotherOriginIsASecurityError()
    {
        var (log, document) = await RunAsync("try { history.pushState(null, '', 'https://other.test/x'); } catch (e) { Log.info(e.name); } Log.info(String(history.length));");
        using (document)
            Assert.Equal(["SecurityError", "1"], log.Texts);
    }

    [Fact]
    public async Task BackFiresPopstateWithTheStateOfTheEntryReturnedTo()
    {
        var (log, document) = await RunAsync("history.replaceState('first', ''); history.pushState('second', '', '/b'); window.onpopstate = function (e) { Log.info('pop ' + e.state + ' ' + location.pathname); }; history.back();");
        using (document)
            Assert.Equal(["pop first /dir/page.html"], log.Texts);
    }

    [Fact]
    public async Task SettingTheHashAddsAnEntryAndFiresHashchange()
    {
        var (log, document) = await RunAsync("window.onhashchange = function (e) { Log.info(e.oldURL + ' -> ' + e.newURL); }; location.hash = 'part'; Log.info(String(history.length));");
        using (document)
        {
            Assert.Equal(["2", "https://pub.test/dir/page.html?q=1 -> https://pub.test/dir/page.html?q=1#part"], log.Texts);
            Assert.Equal(2, document.History.Length);
        }
    }

    [Fact]
    public async Task GoingBackAcrossAFragmentFiresBothEvents()
    {
        var (log, document) = await RunAsync("location.hash = 'x'; setTimeout(function () { window.onpopstate = function () { Log.info('pop'); }; window.onhashchange = function () { Log.info('hash'); }; history.back(); }, 5);");
        using (document)
            Assert.Equal(["pop", "hash"], log.Texts);
    }

    [Fact]
    public async Task AHostCanTraverseTheHistoryAndTheScriptSeesIt()
    {
        var (log, document) = await RunAsync("history.pushState('s', '', '/b'); window.onpopstate = function (e) { Log.info('pop ' + e.state); };");
        using (document)
        {
            document.History.Back();
            await Task.Yield();
            Assert.Equal("https://pub.test/dir/page.html?q=1", document.History.Current.Address.AbsoluteUri);
        }
    }

    [Fact]
    public async Task ReplaceAndAssignOfAFragmentAreDoneInPlace()
    {
        var (log, document) = await RunAsync("location.replace('#r'); Log.info(String(history.length) + location.hash); location.assign('#a'); Log.info(String(history.length) + location.hash);");
        using (document)
            Assert.Equal(["1#r", "2#a"], log.Texts);
    }

    [Fact]
    public async Task ThePageANavigationLoadsRunsItsScriptsOverTheCarriedHistory()
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        context.ResourceLoader = uri => ValueTask.FromResult<PeachDrawing.Core.RNetworkResponse?>(uri.AbsolutePath == "/next.html"
            ? new PeachDrawing.Core.RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TestDocument.Wrap("<script>Log.info(location.href + '|' + history.length);</script>"))), new Dictionary<string, string[]>())
            : null);
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        using var first = await HtmlDocument.LoadAsync(TestDocument.Wrap("<p>one</p>", "<base href='https://pub.test/dir/page.html'>"), context, options);
        using var next = await first.NavigateAsync(new Uri("https://pub.test/next.html"));

        Assert.NotNull(next);
        Assert.Equal(["https://pub.test/next.html|2"], logger.Texts);
    }

    [Fact]
    public async Task ThePageANavigationLeavesGetsPagehideAndUnloadBeforeTheNextPageShows()
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        context.ResourceLoader = uri => ValueTask.FromResult<PeachDrawing.Core.RNetworkResponse?>(uri.AbsolutePath == "/next.html"
            ? new PeachDrawing.Core.RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TestDocument.Wrap("<script>addEventListener('pageshow', function (e) { Log.info('show next ' + e.persisted); });</script>"))), new Dictionary<string, string[]>())
            : null);
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger, KeepAliveForInput = true }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        using var first = await HtmlDocument.LoadAsync(TestDocument.Wrap("<script>addEventListener('pagehide', function () { Log.info('hide first'); }); addEventListener('unload', function () { Log.info('unload first'); });</script>", "<base href='https://pub.test/dir/page.html'>"), context, options);
        using var canvas = context.CreateCanvas(1, 1);
        await first.LayoutAsync(canvas);
        using var next = await first.NavigateAsync(new Uri("https://pub.test/next.html"));

        Assert.NotNull(next);
        Assert.Equal(["hide first", "unload first", "show next false"], logger.Texts);
    }

    [Fact]
    public async Task GoingBackToAPageLoadedAgainGivesItsScriptsTheStateOfTheEntry()
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        context.ResourceLoader = uri => ValueTask.FromResult<PeachDrawing.Core.RNetworkResponse?>(new PeachDrawing.Core.RNetworkResponse(
            new MemoryStream(System.Text.Encoding.UTF8.GetBytes(TestDocument.Wrap(uri.AbsolutePath == "/dir/page.html" ? "<script>Log.info('state ' + JSON.stringify(history.state));</script>" : "<p>other</p>"))), new Dictionary<string, string[]>()));
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger, KeepAliveForInput = true }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };

        using var first = await HtmlDocument.LoadAsync(TestDocument.Wrap("<script>history.replaceState({n: 7}, '');</script>", "<base href='https://pub.test/dir/page.html'>"), context, options);
        using var next = await first.NavigateAsync(new Uri("https://pub.test/other.html"));
        Assert.NotNull(next);
        using var back = await next.GoAsync(-1);

        Assert.NotNull(back);
        Assert.Equal(["state {\"n\":7}"], logger.Texts);
    }

    private static async Task<(HtmlDocument Document, List<PeachBrackets.Navigation.NavigationRequest> Requests, CollectingLogger Log)> LoadListeningAsync(string script)
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        // The listener must be there before the scripts run: it is the page's own context that is told, so it is made first.
        var top = new PeachBrackets.Navigation.BrowsingContext();
        options.BrowsingContext = top;
        var requests = new List<PeachBrackets.Navigation.NavigationRequest>();
        top.Navigator = address => requests.Add(new PeachBrackets.Navigation.NavigationRequest(address, top.Replacing));
        var document = await HtmlDocument.LoadAsync(TestDocument.Wrap($"<script>{script}</script>", "<base href='https://pub.test/dir/page.html'>"), context, options);
        return (document, requests, logger);
    }

    [Fact]
    public async Task ASettingOfLocationToAnotherPageGoesToTheTopContextsNavigator()
    {
        var (document, requests, _) = await LoadListeningAsync("location.href = '/other.html'; location.replace('https://pub.test/again.html');");
        using (document)
        {
            Assert.Equal(
                [new PeachBrackets.Navigation.NavigationRequest(new Uri("https://pub.test/other.html"), false), new PeachBrackets.Navigation.NavigationRequest(new Uri("https://pub.test/again.html"), true)],
                requests);
            Assert.Equal(1, document.History.Length);
        }
    }

    [Fact]
    public async Task TheDocumentsNavigationRequestedEventCarriesThePagesOwnNavigationsToAHostThatLoadsThem()
    {
        var logger = new CollectingLogger();
        var context = await TestDocument.NewContextAsync();
        var served = new List<Uri>();
        context.ResourceLoader = uri =>
        {
            served.Add(uri);
            return ValueTask.FromResult<PeachDrawing.Core.RNetworkResponse?>(new PeachDrawing.Core.RNetworkResponse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes("<p>there</p>")), new Dictionary<string, string[]>()));
        };
        var options = new HtmlDocumentOptions
        {
            MediaType = MediaType.Screen,
            PageWidthPoints = 300,
            ScriptHost = new JintScriptHost(new JintScriptOptions { Logger = logger, KeepAliveForInput = true }),
            MeasuringCanvasFactory = () => context.CreateCanvas(1, 1),
        };
        using var first = await HtmlDocument.LoadAsync(TestDocument.Wrap("<button id=go onclick=\"location.href = '/there.html'\">x</button><a id=link href='/linked.html'>l</a>", "<base href='https://pub.test/dir/page.html'>"), context, options);
        using var canvas = context.CreateCanvas(1, 1);
        await first.LayoutAsync(canvas);
        var requested = new List<PeachBrackets.Navigation.NavigationRequest>();
        first.NavigationRequested += requested.Add;

        var result = await first.DispatchScriptInputAsync(first.GetElement("go"), new PeachBrackets.ScriptHosting.ScriptInput("click"), canvas);
        Assert.Empty(result.Navigations);
        Assert.Equal(new Uri("https://pub.test/there.html"), Assert.Single(requested).Address);

        // A link is still the host's own to follow (its target says how), as before.
        var linked = await first.DispatchScriptInputAsync(first.GetElement("link"), new PeachBrackets.ScriptHosting.ScriptInput("click"), canvas);
        Assert.EndsWith("/linked.html", Assert.Single(linked.Navigations).Url);

        using var second = await first.NavigateAsync(requested[0].Address, requested[0].Replace);
        Assert.NotNull(second);
        Assert.Equal(2, second.History.Length);
    }
}
