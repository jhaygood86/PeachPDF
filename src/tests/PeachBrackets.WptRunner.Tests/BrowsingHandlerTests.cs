using System.Text;
using PeachBrackets.WptRunner.Server;

namespace PeachBrackets.WptRunner.Tests;

/// <summary>The ported handlers of html/browsers, the iframe element, frame embedding and the policy directories answer as the Python files do.</summary>
public sealed class BrowsingHandlerTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("wpt-browsing-").FullName;
    private readonly WptServer _server;

    public BrowsingHandlerTests() => _server = new WptServer(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private ServerResponse Send(string method, string pathAndQuery, Dictionary<string, string>? headers = null, string? body = null) =>
        _server.Handle(new ServerRequest(method, new Uri(WptServer.Origin + "/" + pathAndQuery), headers, body is null ? null : Encoding.UTF8.GetBytes(body)));

    private ServerResponse Get(string pathAndQuery, Dictionary<string, string>? headers = null) => Send("GET", pathAndQuery, headers);

    private static string Text(ServerResponse response) => Encoding.UTF8.GetString(response.Body);

    private static IEnumerable<string> Values(ServerResponse response, string name) =>
        response.Headers.Where(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value);

    [Fact]
    public void EveryPortedPathIsRegisteredInTheTable()
    {
        foreach (var (path, _) in BrowsingHandlers.All())
            Assert.NotNull(WptHandlers.Find(path));
    }

    [Fact]
    public void EveryHandlerAnswersWithoutThrowing()
    {
        foreach (var (path, _) in BrowsingHandlers.All())
        {
            foreach (var method in new[] { "GET", "POST", "OPTIONS" })
            {
                var response = Send(method, path + "?id=a&value=b&uuid=u&token=t&url=%2Fx&policy=p&location=%2Fy&sandbox=allow-scripts&coop=&coep=&reportID=r", body: "body");
                Assert.InRange(response.Status, 100, 599);
            }
        }
    }

    [Fact]
    public void TheNameStashesKeepAValueUntilItIsTaken()
    {
        foreach (var path in new[] { "html/browsers/windows/resources/window-name-stash.py", "html/browsers/browsing-the-web/history-traversal/resources/unset_context_name_stash.py" })
        {
            Assert.Equal("NONE", Text(Get(path + "?id=k")));
            Assert.Equal("OK", Text(Send("POST", path + "?id=k&value=name1")));
            Assert.Equal("OK", Text(Send("POST", path + "?id=k&value=name2")));
            Assert.Equal("name2", Text(Get(path + "?id=k")));
            Assert.Equal("NONE", Text(Get(path + "?id=k")));
        }
    }

    [Fact]
    public void TheIframeStashReturnsAPostedBodyOnce()
    {
        const string Path = "html/semantics/embedded-content/the-iframe-element/stash.py";
        Send("POST", Path + "?id=i", body: "payload");
        Assert.Equal("payload", Text(Get(Path + "?id=i")));
        Assert.Empty(Get(Path + "?id=i").Body);
    }

    [Fact]
    public void TheDownloadStashRecordsATokenForAnAnchorDownloadAndReportsIt()
    {
        const string Path = "html/semantics/embedded-content/the-iframe-element/support/download_stash.py";
        Assert.Equal("TOKEN_NOT_SET", Text(Get(Path + "?token=t&verify-token=1")));
        var download = Get(Path + "?token=t");
        Assert.Equal("nosniff", download.Get("X-Content-Type-Options"));
        Assert.Null(download.Get("Content-Disposition"));
        Assert.Equal("TOKEN_SET", Text(Get(Path + "?token=t&verify-token=1")));
        Assert.Equal("TOKEN_NOT_SET", Text(Get(Path + "?token=t&verify-token=1")));

        Assert.Equal("attachment", Get(Path + "?token=u&finish-delay=100").Get("Content-Disposition"));
    }

    [Fact]
    public void ARedirectHandlerSendsToTheLocationOrTheQuery()
    {
        var redirect = Get("html/browsers/browsing-the-web/navigating-across-documents/resources/redirect.py?location=%2Ftarget");
        Assert.Equal(302, redirect.Status);
        Assert.Equal("/target", redirect.Get("Location"));

        var coop = Get("html/cross-origin-opener-policy/resources/redirect.py?/elsewhere?a=b");
        Assert.Equal(302, coop.Status);
        Assert.Equal("/elsewhere?a=b", coop.Get("Location"));
    }

    [Fact]
    public void ASingleRedirectRedirectsOnceForAUuid()
    {
        const string Path = "html/browsers/browsing-the-web/navigating-across-documents/resources/no-cache-single-redirect.py";
        var first = Get(Path + "?uuid=one&location=%2Fgo");
        Assert.Equal(302, first.Status);
        Assert.Equal("/go", first.Get("Location"));
        Assert.Equal("no-store", first.Get("Cache-Control"));

        var second = Get(Path + "?uuid=one&location=%2Fgo");
        Assert.Equal(200, second.Status);
        Assert.Equal("No redirect", Text(second));
        Assert.Equal(302, Get(Path + "?uuid=one&location=%2Fgo").Status);
    }

    [Fact]
    public void TheRefreshPagesSetTheirHeader()
    {
        const string Base = "html/browsers/browsing-the-web/navigating-across-documents/refresh/resources/";
        var text = Get(Base + "refresh.py");
        Assert.StartsWith("0;./refreshed.txt?", text.Get("Refresh"));
        Assert.Equal("text/plain", text.Get("Content-Type"));
        Assert.Equal("Not refreshed.\n", Text(text));

        var svg = Get(Base + "refresh-with-svg.py");
        Assert.Equal("image/svg+xml", svg.Get("Content-Type"));
        Assert.Contains("<svg", Text(svg));
    }

    [Fact]
    public void ASlowPageAnswersItsBody_WithCorsOnRequest()
    {
        const string Path = "html/browsers/browsing-the-web/back-forward-cache/resources/slow.py";
        Assert.Equal("Body", Text(Get(Path)));
        Assert.Null(Get(Path).Get("Access-Control-Allow-Origin"));
        Assert.Equal("*", Get(Path + "?cors").Get("Access-Control-Allow-Origin"));
        Assert.Equal("text/html", Get("html/browsers/browsing-the-web/overlapping-navigations-and-traversals/resources/slow.py").Get("Content-Type"));
    }

    [Fact]
    public void TheExecutorWindowNamesItsUuidScriptsAndRequestHeaders()
    {
        var response = Get("html/browsers/browsing-the-web/remote-context-helper/resources/executor-window.py?uuid=abc&script=%2Fa.js&startOn=pageshow", new() { ["X-Test"] = "v1" });
        var text = Text(response);
        Assert.Contains("requestExecutor(\"abc\", 'pageshow')", text);
        Assert.Contains("<script src='/a.js'></script>", text);
        Assert.Contains("window.__requestHeaders.append(\"x-test\", \"v1\");", text);
        Assert.Contains("<base href=", text);

        Assert.Contains("requestExecutor(\"z\", null)", Text(Get("html/browsers/browsing-the-web/remote-context-helper/resources/executor-window.py?uuid=z")));
    }

    [Fact]
    public void TheReloadPostPageHasItsFormAndButton()
    {
        var text = Text(Get("html/browsers/history/the-location-interface/resources/reload_post_1-1.py"));
        Assert.Contains("opener.next()", text);
        Assert.Contains("method=\"POST\"", text);
    }

    [Fact]
    public void TheOriginAgentClusterPageSendsTheHeaderOrRedirectsWithoutRedirectFirst()
    {
        const string Path = "html/browsers/origin/origin-keyed-agent-clusters/resources/send-oac-header.py";
        Assert.Equal("?1", Get(Path + "?header=%3F1").Get("Origin-Agent-Cluster"));
        Assert.Null(Get(Path).Get("Origin-Agent-Cluster"));

        var redirect = Get(Path + "?redirect-first&header=%3F0&send-loaded-message");
        Assert.Equal(302, redirect.Status);
        Assert.EndsWith("send-oac-header.py?header=?0&send-loaded-message", redirect.Get("Location"));
    }

    [Fact]
    public void TheDispatcherQueuesPostsPerUuidAndAnswersThemInOrder()
    {
        const string Path = "common/dispatcher/dispatcher.py";
        Assert.Equal("not ready", Text(Get(Path + "?uuid=q")));
        Assert.Equal("done", Text(Send("POST", Path + "?uuid=q", body: "first")));
        Assert.Equal("done", Text(Send("POST", Path + "?uuid=q", body: "second")));
        Assert.Equal("first", Text(Get(Path + "?uuid=q")));
        Assert.Equal("second", Text(Get(Path + "?uuid=q")));
        Assert.Equal("not ready", Text(Get(Path + "?uuid=q")));

        var options = Send("OPTIONS", Path + "?uuid=q", new() { ["Origin"] = "http://a.test" });
        Assert.Equal("http://a.test", options.Get("Access-Control-Allow-Origin"));
        Assert.Equal("true", options.Get("Access-Control-Allow-Credentials"));
        Assert.Equal("*", Get(Path + "?uuid=q").Get("Access-Control-Allow-Origin"));
        Assert.Equal("max-age=31536000", Get(Path + "?uuid=q&cacheable").Get("Cache-Control"));

        Get(Path + "?uuid=h&show-headers", new() { ["X-A"] = "1" });
        Assert.Contains("\"X-A\":\"1\"", Text(Get(Path + "?uuid=h")));
    }

    [Fact]
    public void EchoHeadersListsTheRequestHeaders()
    {
        var text = Text(Get("xhr/resources/echo-headers.py", new() { ["X-Foo"] = "bar" }));
        Assert.StartsWith("[", text);
        Assert.Contains("('X-Foo', 'bar')", text);
    }

    [Fact]
    public void FrameOptionsPagesSendTheirHeaders()
    {
        var response = Get("x-frame-options/support/xfo.py?value=DENY&value2=SAMEORIGIN&csp_value=frame-ancestors%20%27none%27");
        Assert.Equal(["DENY", "SAMEORIGIN"], Values(response, "X-Frame-Options"));
        Assert.Equal("frame-ancestors 'none'", response.Get("Content-Security-Policy"));
        Assert.Contains("postMessage('Loaded'", Text(response));

        var redirect = Get("x-frame-options/support/redirect.py?value=DENY&url=%2Fgo");
        Assert.Equal(302, redirect.Status);
        Assert.Equal("DENY", redirect.Get("X-Frame-Options"));
        Assert.Equal("/go", redirect.Get("Location"));

        var nested = Text(Get("x-frame-options/support/nested.py?origin=http://o.test&value=DENY&loadShouldSucceed=true"));
        Assert.Contains("http://o.test/x-frame-options/support/xfo.py?value=DENY", nested);
        Assert.Contains("true != true", nested);
    }

    [Fact]
    public void ThePolicyEchoPagesSendTheGivenPolicies()
    {
        Assert.Equal("img-src 'none'", Get("content-security-policy/support/echo-policy.py?policy=img-src%20%27none%27").Get("Content-Security-Policy"));

        var multiple = Get("content-security-policy/embedded-enforcement/support/echo-policy-multiple.py?id=m&policy=a&policy2=b&policy3=c");
        Assert.Equal(["a", "b", "c"], Values(multiple, "Content-Security-Policy"));
        Assert.Contains("response[\"id\"] = \"m\"", Text(multiple));

        var parsed = Get("content-security-policy/parsing/support/csp.py?policy=default-src%20%27none%27");
        Assert.Equal("default-src 'none'", parsed.Get("Content-Security-Policy"));
        Assert.Contains("<p>default-src 'none'</p>", Text(parsed));

        var eval = Get("content-security-policy/unsafe-eval/support/echo-eval-with-policy.py?policy=script-src%20%27self%27");
        Assert.Equal("script-src 'self'", eval.Get("Content-Security-Policy"));
        Assert.Contains("check_eval", Text(eval));

        var resource = Get("content-security-policy/support/resource.py");
        Assert.Equal("*", resource.Get("Access-Control-Allow-Origin"));
        Assert.Contains("success", Text(resource));
    }

    [Fact]
    public void TheNotEmbeddableFrameForbidsAncestorsAndMayBeReportOnly()
    {
        var enforced = Get("content-security-policy/reporting/support/not-embeddable-frame.py?reportID=r1&xFrameOptions=DENY&reportUriBase=http://h.test");
        Assert.Equal("DENY", enforced.Get("X-Frame-Options"));
        Assert.Equal("frame-ancestors 'none'; report-uri http://h.test/reporting/resources/report.py?op=put&reportID=r1", enforced.Get("Content-Security-Policy"));

        var reportOnly = Get("content-security-policy/reporting/support/not-embeddable-frame.py?reportID=r1&reportOnly=true");
        Assert.Null(reportOnly.Get("Content-Security-Policy"));
        Assert.NotNull(reportOnly.Get("Content-Security-Policy-Report-Only"));
    }

    [Fact]
    public void TheCookieSetterNamesItsCookieAndPath()
    {
        var response = Get("content-security-policy/reporting/support/set-cookie.py?name=c&path=%2Fp");
        Assert.StartsWith("c=1; Path=/p; Expires=09 Jun ", response.Get("Set-Cookie"));
        Assert.Equal("application/json", response.Get("Content-Type"));
        Assert.StartsWith("c=v;", Get("content-security-policy/reporting/support/set-cookie.py?name=c&path=%2Fp&value=v").Get("Set-Cookie"));
    }

    [Fact]
    public void TheNotModifiedPageSendsADifferentPolicyOnRevalidation()
    {
        const string Path = "content-security-policy/generic/support/304-response.py";
        var first = Get(Path);
        Assert.Equal(200, first.Status);
        Assert.Contains("'nonce-abc'", first.Get("Content-Security-Policy"));
        Assert.Contains("abc_executed", Text(first));

        var second = Get(Path, new() { ["If-None-Match"] = "123456" });
        Assert.Equal(304, second.Status);
        Assert.Contains("'nonce-def'", second.Get("Content-Security-Policy"));
        Assert.Empty(second.Body);
    }

    [Fact]
    public void TheReferrerPagesEchoTheRefererAndRefreshWithAPolicy()
    {
        Assert.Contains("<p id=referrer>http://a.test/page</p>", Text(Get("referrer-policy/generic/resources/referrer.py", new() { ["Referer"] = "http://a.test/page" })));
        Assert.Contains("<p id=referrer></p>", Text(Get("referrer-policy/generic/resources/referrer.py")));

        var refresh = Get("referrer-policy/generic/resources/refresh-policy.py?url=%2Fnext&policy=origin");
        Assert.Equal("0; url=/next", refresh.Get("Refresh"));
        Assert.Equal("origin", refresh.Get("Referrer-Policy"));
        Assert.Contains("Refreshing to /next", Text(refresh));

        var none = Get("referrer-policy/generic/resources/refresh-policy.py?policy=no-referrer");
        Assert.Null(none.Get("Refresh"));
        Assert.Contains("Not refreshing", Text(none));
    }

    [Fact]
    public void TheCrossOriginPolicyPagesSendTheirHeaders()
    {
        var coep = Get("html/cross-origin-embedder-policy/resources/empty-coep.py?value=require-corp&value=credentialless");
        Assert.Equal(["require-corp", "credentialless"], Values(coep, "Cross-Origin-Embedder-Policy"));

        var sandbox = Get("html/cross-origin-opener-policy/resources/csp-sandbox.py?coop=same-origin&coep=&sandbox=allow-scripts");
        Assert.Equal("same-origin", sandbox.Get("Cross-Origin-Opener-Policy"));
        Assert.Null(sandbox.Get("Cross-Origin-Embedder-Policy"));
        Assert.Equal("sandbox allow-scripts;", sandbox.Get("Content-Security-Policy"));
        Assert.Contains("coop-coep.py", Text(sandbox));
    }

    [Fact]
    public void AScriptHelperThatNamesAnUnportedHandlerIsFoundThroughThePage()
    {
        // The page names only a .js helper, which names a handler with no port: the test is skipped by name, as for a page that names it itself.
        Directory.CreateDirectory(Path.Combine(_root, "dir"));
        File.WriteAllText(Path.Combine(_root, "dir", "helper.js"), "fetch('missing-handler.py');");
        File.WriteAllText(Path.Combine(_root, "dir", "missing-handler.py"), "def main(request, response): pass");
        File.WriteAllText(Path.Combine(_root, "dir", "page.html"), "<script src=\"helper.js\"></script>");

        var evaluator = new TestharnessEvaluator(_root);
        Assert.Equal("dir/missing-handler.py", evaluator.UnportedHandler("dir/page.html", File.ReadAllText(Path.Combine(_root, "dir", "page.html"))));
    }
}
