using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Tests;

/// <summary>A window a page opens with <c>window.open</c> when no host shows windows: a document of the engine the opener's script can read, write and message.</summary>
public class PopupWindowTests
{
    private sealed class PagesNetwork(Dictionary<string, (string Body, string[] Headers)> pages) : IScriptNetwork
    {
        public List<ScriptNetworkRequest> Requests { get; } = [];

        public ValueTask<ScriptNetworkResponse?> SendAsync(ScriptNetworkRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (!pages.TryGetValue(request.Url.AbsoluteUri, out var page))
                return ValueTask.FromResult<ScriptNetworkResponse?>(new(404, "Not Found", [], [], request.Url));

            List<KeyValuePair<string, string>> headers = [new("Content-Type", "text/html")];
            foreach (var line in page.Headers)
            {
                var split = line.Split(':', 2);
                headers.Add(new(split[0].Trim(), split[1].Trim()));
            }

            return ValueTask.FromResult<ScriptNetworkResponse?>(new(200, "OK", headers, System.Text.Encoding.UTF8.GetBytes(page.Body), request.Url));
        }
    }

    private static async Task<(CollectingLogger Log, PagesNetwork Network)> RunAsync(string body, Dictionary<string, (string Body, string[] Headers)> pages, Dictionary<string, string[]>? headers = null)
    {
        var logger = new CollectingLogger();
        var network = new PagesNetwork(pages);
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

        using var document = await HtmlDocument.LoadAsync(TestDocument.Wrap(body, "<base href='https://pub.test/dir/page.html'>"), context, options);
        Assert.True(logger.Errors.Count == 0, string.Join(" / ", logger.Errors));
        return (logger, network);
    }

    private static Dictionary<string, (string, string[])> Pages(params (string Url, string Body, string[] Headers)[] pages) =>
        pages.ToDictionary(p => p.Url, p => (p.Body, p.Headers));

    [Fact]
    public async Task ASameOriginPopupIsADocumentTheOpenerCanReadWhoseScriptsRan()
    {
        var pages = Pages(("https://pub.test/pop.html", "<p id=p>hello</p><script>window.fromPopup = 'ran'; Log.info('popup opener ' + (window.opener !== null));</script>", []));
        var (log, _) = await RunAsync("<script>var w = window.open('/pop.html', 'pop'); Log.info(w.fromPopup + '|' + w.document.getElementById('p').textContent + '|' + w.name + '|' + (w.opener === window) + '|' + w.closed); w.close(); Log.info(String(w.closed));</script>", pages);

        Assert.Equal(["popup opener true", "ran|hello|pop|true|false", "true"], log.Texts);
    }

    [Fact]
    public async Task ABlankPopupTakesTheDocumentThatTheOpenerWritesIntoIt()
    {
        var (log, _) = await RunAsync("<script>var w = window.open(); w.document.open(); w.document.write('<p id=x>written</p><script>window.ran = 1<\\/script>'); w.document.close(); Log.info(w.document.getElementById('x').textContent + '|' + w.ran + '|' + w.location.href);</script>", []);

        Assert.Equal(["written|1|about:blank"], log.Texts);
    }

    [Fact]
    public async Task APopupAndItsOpenerPostMessagesToEachOther()
    {
        var pages = Pages(("https://pub.test/pop.html", "<script>addEventListener('message', function (e) { Log.info('popup got ' + e.data); opener.postMessage('pong', '*'); });</script>", []));
        var (log, _) = await RunAsync("<script>var w = window.open('/pop.html'); addEventListener('message', function (e) { Log.info('opener got ' + e.data + ' from ' + (e.source === w)); }); w.postMessage('ping', '*'); setTimeout(function () {}, 50);</script>", pages);

        Assert.Equal(["popup got ping", "opener got pong from true"], log.Texts);
    }

    [Fact]
    public async Task APopupOfAnotherOriginIsAWallTheOpenerCannotReadThrough()
    {
        var pages = Pages(("https://other.test/pop.html", "<script>window.secret = 1;</script>", []));
        var (log, _) = await RunAsync("<script>var w = window.open('https://other.test/pop.html'); try { w.document; Log.info('read'); } catch (e) { Log.info(e.name); } Log.info(String(w.closed));</script>", pages);

        Assert.Equal(["SecurityError", "false"], log.Texts);
    }

    [Fact]
    public async Task AWindowOpenedWithNoOpenerIsNotGivenBack()
    {
        var pages = Pages(("https://pub.test/pop.html", "<script>Log.info('popup opener ' + opener);</script>", []));
        var (log, _) = await RunAsync("<script>var w = window.open('/pop.html', '', 'noopener'); Log.info(String(w));</script>", pages);

        Assert.Equal(["popup opener null", "null"], log.Texts);
    }

    [Fact]
    public async Task AnOpenerPolicyOfTheOpenedPageThatDoesNotMatchCutsTheWindowOffFromItsOpener()
    {
        var pages = Pages(("https://pub.test/pop.html", "<script>Log.info('popup opener ' + opener + ' name ' + JSON.stringify(window.name));</script>", ["Cross-Origin-Opener-Policy: same-origin"]));
        var (log, _) = await RunAsync("<script>var w = window.open('/pop.html', 'named'); Log.info(w.closed + ' ' + (window.open('', 'named') === w));</script>", pages);

        Assert.Equal(["popup opener null name \"\"", "true false"], log.Texts);
    }

    [Fact]
    public async Task APopupThatNavigatesItselfShowsTheNewDocumentThroughTheSameWindow()
    {
        var pages = Pages(
            ("https://pub.test/one.html", "<script>window.page = 'one'; Log.info('one'); </script>", []),
            ("https://pub.test/two.html", "<script>window.page = 'two'; addEventListener('pagehide', function () {}); Log.info('two');</script>", []));
        var (log, _) = await RunAsync("<script>var w = window.open('/one.html'); var before = w.page; w.location.href = '/two.html'; Log.info(before + ' ' + w.page);</script>", pages);

        Assert.Equal(["one", "two", "one two"], log.Texts);
    }

    [Fact]
    public async Task AFramedPageThatMayNotOpenWindowsStillGetsNullAndNoEngine()
    {
        var (log, network) = await RunAsync("<iframe sandbox='allow-scripts' srcdoc=\"&lt;script&gt;Log.info(String(window.open('/x.html')));&lt;/script&gt;\"></iframe>", []);

        Assert.Equal(["null"], log.Texts);
        Assert.DoesNotContain(network.Requests, r => r.Url.AbsolutePath == "/x.html");
    }
}
