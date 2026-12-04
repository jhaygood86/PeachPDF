using System.Text;

namespace PeachBrackets.WptRunner.Server;

/// <summary>
/// C# ports of the <c>.py</c> handlers that <c>html/browsers/</c>, the iframe element, the frame-embedding and policy directories
/// (<c>x-frame-options/</c>, <c>content-security-policy/</c>, <c>referrer-policy/</c>, <c>html/cross-origin-*</c>) and the remote-context helper use. Each
/// stands for the Python file of the same path. Where the Python sleeps before or while writing, the port answers at once with the same content (the clock
/// here is virtual and a response is delivered whole).
/// </summary>
internal static class BrowsingHandlers
{
    private const string Browsers = "html/browsers/";

    public static IEnumerable<KeyValuePair<string, Action<ServerRequest, ServerResponse>>> All()
    {
        yield return new(Browsers + "browsing-the-web/back-forward-cache/resources/slow.py", Slow);
        yield return new(Browsers + "browsing-the-web/history-traversal/resources/unset_context_name_stash.py", NameStash);
        yield return new(Browsers + "windows/resources/window-name-stash.py", NameStash);
        yield return new(Browsers + "browsing-the-web/navigating-across-documents/refresh/resources/refresh.py", RefreshText);
        yield return new(Browsers + "browsing-the-web/navigating-across-documents/refresh/resources/refresh-with-svg.py", RefreshSvg);
        yield return new(Browsers + "browsing-the-web/navigating-across-documents/resources/no-cache-single-redirect.py", SingleRedirect);
        yield return new(Browsers + "browsing-the-web/navigating-across-documents/resources/redirect.py", LocationRedirect);
        yield return new(Browsers + "browsing-the-web/overlapping-navigations-and-traversals/resources/slow.py", (_, response) => response.Set("Content-Type", "text/html"));
        yield return new(Browsers + "browsing-the-web/remote-context-helper/resources/executor-window.py", ExecutorWindow);
        yield return new(Browsers + "history/the-location-interface/resources/reload_post_1-1.py", ReloadPost);
        yield return new(Browsers + "origin/origin-keyed-agent-clusters/resources/send-oac-header.py", SendOriginAgentClusterHeader);

        yield return new("html/semantics/embedded-content/the-iframe-element/stash.py", IframeStash);
        yield return new("html/semantics/embedded-content/the-iframe-element/support/download_stash.py", DownloadStash);
        yield return new("xhr/resources/echo-headers.py", EchoHeaders);
        yield return new("common/dispatcher/dispatcher.py", Dispatcher);

        yield return new("x-frame-options/support/xfo.py", FrameOptions);
        yield return new("x-frame-options/support/redirect.py", FrameOptionsRedirect);
        yield return new("x-frame-options/support/nested.py", FrameOptionsNested);

        yield return new("content-security-policy/support/echo-policy.py", EchoPolicy);
        yield return new("content-security-policy/support/resource.py", (_, response) =>
        {
            response.Set("Access-Control-Allow-Origin", "*");
            response.SetText("{ \"result\": \"success\" }");
        });
        yield return new("content-security-policy/embedded-enforcement/support/echo-policy-multiple.py", EchoPolicyMultiple);
        yield return new("content-security-policy/reporting/support/not-embeddable-frame.py", NotEmbeddableFrame);
        yield return new("content-security-policy/reporting/support/set-cookie.py", SetCookie);
        yield return new("content-security-policy/generic/support/304-response.py", NotModified);
        yield return new("content-security-policy/parsing/support/csp.py", ParsedPolicy);
        yield return new("content-security-policy/unsafe-eval/support/echo-eval-with-policy.py", EchoEvalWithPolicy);

        yield return new("referrer-policy/generic/resources/referrer.py", Referrer);
        yield return new("referrer-policy/generic/resources/refresh-policy.py", RefreshPolicy);

        yield return new("html/cross-origin-embedder-policy/resources/empty-coep.py", EmptyCoep);
        yield return new("html/cross-origin-opener-policy/resources/redirect.py", QueryRedirect);
        yield return new("html/cross-origin-opener-policy/resources/csp-sandbox.py", CspSandbox);
    }

    // The body of the response: Content-Type text/html and the text.
    private static void Html(ServerResponse response, string text)
    {
        response.Set("Content-Type", "text/html");
        response.SetText(text);
    }

    // back-forward-cache slow.py: the delays only space out the header and the body; the answer is the same.
    private static void Slow(ServerRequest request, ServerResponse response)
    {
        if (request.Has("cors"))
            response.Set("Access-Control-Allow-Origin", "*");

        response.SetText("Body");
    }

    // window-name-stash.py and unset_context_name_stash.py: a POST stores `value` under `id`, a GET takes it back (or says NONE).
    private static void NameStash(ServerRequest request, ServerResponse response)
    {
        var key = request.First("id") ?? string.Empty;
        var stash = request.Server!.Stash;
        if (request.Method == "POST")
        {
            stash.Take(key);
            stash.Put(key, request.First("value") ?? string.Empty);
            response.SetText("OK");
            return;
        }

        response.SetText(stash.Take(key) as string ?? "NONE");
    }

    // refresh.py: a text page whose Refresh header names a URL with bytes that are not UTF-8 (the header is bytes, read as Latin-1).
    private static void RefreshText(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Type", "text/plain");
        response.Set("Refresh", "0;./refreshed.txt?\u0080ÿ");
        response.SetText("Not refreshed.\n");
    }

    private static void RefreshSvg(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Type", "image/svg+xml");
        response.Set("Refresh", "0;./refreshed.txt");
        response.SetText("<svg version=\"1.1\" xmlns=\"http://www.w3.org/2000/svg\"><text y=\"14\" text-anchor=\"left\" >Not refreshed.</text></svg>\n");
    }

    // no-cache-single-redirect.py: the first request for a uuid redirects to `location`, the next answers "No redirect".
    private static void SingleRedirect(ServerRequest request, ServerResponse response)
    {
        response.Set("Cache-Control", "no-store");
        var uuid = request.First("uuid") ?? string.Empty;
        var stash = request.Server!.Stash;
        if (stash.Take(uuid) is null)
        {
            response.Status = 302;
            response.Set("Location", request.First("location") ?? string.Empty);
            stash.Put(uuid, "sentinel value");
            return;
        }

        Html(response, "No redirect");
    }

    private static void LocationRedirect(ServerRequest request, ServerResponse response)
    {
        response.Status = 302;
        response.Set("Location", request.First("location") ?? string.Empty);
    }

    // executor-window.py: the page of a remote context (the helper scripts, the request headers it saw as a Headers object, the executor's uuid).
    private static void ExecutorWindow(ServerRequest request, ServerResponse response)
    {
        var headers = new StringBuilder();
        foreach (var (name, value) in request.Headers)
            headers.Append("window.__requestHeaders.append(").Append(JsonString(name.ToLowerInvariant())).Append(", ").Append(JsonString(value)).Append(");\n");

        response.Status = int.TryParse(request.First("status"), out var status) && request.Headers.Count > 0 ? status : 200;
        var scripts = string.Join('\n', request.All("script").Select(s => $"<script src='{System.Net.WebUtility.HtmlEncode(s)}'></script>"));
        var startOn = request.First("startOn");
        Html(response, $"""

            <!DOCTYPE HTML>
            <base href="{System.Net.WebUtility.HtmlEncode(request.Url.ToString())}">
            <script src="/common/dispatcher/dispatcher.js"></script>
            <script src="./executor-common.js"></script>
            <script src="./executor-window.js"></script>

            {scripts}
            <body>
            <script>
            window.__requestHeaders = new Headers();
            {headers}requestExecutor("{request.First("uuid")}", {(startOn is null ? "null" : $"'{startOn}'")});
            </script>

            """);
    }

    private static string JsonString(string text) => System.Text.Json.JsonSerializer.Serialize(text);

    // reload_post_1-1.py: a page that tells its opener it loaded and offers a POST form and a reload button.
    private static void ReloadPost(ServerRequest request, ServerResponse response) => Html(response, """

        <script>
            onload = function() {opener.next()}
            document.write(Math.random());
        </script>
        <form method="POST" action="">
            <input type=hidden name=test value=test>
            <input type=submit>
        </form>
        <button onclick="location.reload()">Reload</button>

        """);

    // send-oac-header.py: the Origin-Agent-Cluster header the query gives, or a redirect that first drops `redirect-first` from the query.
    private static void SendOriginAgentClusterHeader(ServerRequest request, ServerResponse response)
    {
        if (request.Has("redirect-first"))
        {
            var pieces = new List<string>();
            if (request.Has("header"))
                pieces.Add("header=" + request.First("header"));
            if (request.Has("send-loaded-message"))
                pieces.Add("send-loaded-message");

            response.Status = 302;
            response.Set("Location", "/html/browsers/origin/origin-keyed-agent-clusters/resources/send-oac-header.py?" + string.Join('&', pieces));
            return;
        }

        if (request.Has("header"))
            response.Set("Origin-Agent-Cluster", request.First("header")!);

        Html(response, """

            <!DOCTYPE html>
            <meta charset="utf-8">
            <title>Helper page for origin-keyed agent cluster tests</title>

            <body>
            <script type="module" src="send-header-page-script.mjs"></script>

            """);
    }

    // the-iframe-element/stash.py: a POST keeps its body under `id`, a GET takes it back.
    private static void IframeStash(ServerRequest request, ServerResponse response)
    {
        var key = request.First("id") ?? string.Empty;
        var stash = request.Server!.Stash;
        if (request.Method == "POST")
        {
            stash.Put(key, request.Body);
            return;
        }

        response.Body = stash.Take(key) as byte[] ?? [];
    }

    // download_stash.py: `<a download>` and a navigation to a download record the token; `verify-token` reads whether one was.
    private static void DownloadStash(ServerRequest request, ServerResponse response)
    {
        var token = request.First("token") ?? string.Empty;
        var stash = request.Server!.Stash;
        response.Set("Content-Type", "text/html");
        response.Set("X-Content-Type-Options", "nosniff");
        if (request.Has("verify-token"))
        {
            response.SetText(stash.Take(token) is not null ? "TOKEN_SET" : "TOKEN_NOT_SET");
            return;
        }

        if (request.First("finish-delay") is not null)
            response.Set("Content-Disposition", "attachment");

        stash.Put(token, true);
    }

    // xhr echo-headers.py: the request's headers as the text of a Python list of pairs.
    private static void EchoHeaders(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Type", "text/plain");
        response.SetText("[" + string.Join(", ", request.Headers.Select(h => $"('{h.Key}', '{h.Value}')")) + "]");
    }

    // common/dispatcher/dispatcher.py: a queue per `uuid` that one side posts to and the other reads from.
    private static void Dispatcher(ServerRequest request, ServerResponse response)
    {
        response.Set("Access-Control-Allow-Credentials", "true");
        response.Set("Access-Control-Allow-Methods", "OPTIONS, GET, POST");
        response.Set("Access-Control-Allow-Headers", "Content-Type");
        response.Set("Access-Control-Allow-Origin", request.Headers.TryGetValue("Origin", out var origin) && origin.Length > 0 ? origin : "*");
        response.Set("Cache-Control", request.Has("cacheable") ? "max-age=31536000" : "no-cache, no-store, must-revalidate");
        if (request.Method == "OPTIONS")
            return;

        const string directory = "/common/dispatcher";
        var uuid = request.First("uuid") ?? string.Empty;
        var stash = request.Server!.Stash;
        var queue = stash.Take(uuid, directory) as List<byte[]> ?? [];
        if (request.Has("show-headers"))
        {
            var json = System.Text.Json.JsonSerializer.Serialize(request.Headers.ToDictionary(h => h.Key, h => h.Value));
            queue.Add(Encoding.UTF8.GetBytes(json));
            response.Body = [];
        }
        else if (request.Method == "POST")
        {
            queue.Add(request.Body);
            response.SetText("done");
        }
        else if (queue.Count == 0)
        {
            response.SetText("not ready");
        }
        else
        {
            response.Body = queue[0];
            queue.RemoveAt(0);
        }

        stash.Put(uuid, queue, directory);
    }

    // xfo.py: a page that tells its parent it loaded, with one or two X-Frame-Options and optionally a CSP.
    private static void FrameOptions(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Type", "text/html");
        response.Append("X-Frame-Options", request.First("value") ?? string.Empty);
        if (request.Has("value2"))
            response.Append("X-Frame-Options", request.First("value2")!);

        if (request.Has("csp_value"))
            response.Append("Content-Security-Policy", request.First("csp_value")!);

        response.SetText("""
            <!DOCTYPE html>
                    <html>
                    <head>
                      <title>XFO.</title>
                      <script>window.parent.postMessage('Loaded', '*');</script>
                    </head>
                    <body>
                      Loaded
                    </body>
                    </html>

            """);
    }

    private static void FrameOptionsRedirect(ServerRequest request, ServerResponse response)
    {
        response.Status = 302;
        response.Set("X-Frame-Options", request.First("value") ?? string.Empty);
        response.Set("Location", request.First("url") ?? string.Empty);
    }

    private static void FrameOptionsNested(ServerRequest request, ServerResponse response)
    {
        var origin = request.First("origin") ?? string.Empty;
        var value = request.First("value") ?? string.Empty;
        var shouldSucceed = request.First("loadShouldSucceed") ?? "false";
        Html(response, """
            <!DOCTYPE html>
            <title>XFO.</title>
            <body>
            <script>
              var gotMessage = false;
              window.addEventListener("message", e => {
                gotMessage = true;
                window.parent.postMessage(e.data, "*");
              });

              var i = document.createElement("iframe");
              i.src = "%ORIGIN%/x-frame-options/support/xfo.py?value=%VALUE%";
              i.onload = _ => {
                // Why 100ms timeout? Because that seems to be enough to stop the
                // load event from racing with the onmessage event, and it's at least
                // as long as the two renderAnimationFrame calls that used to be here.
                setTimeout(_ => {
                  if (!gotMessage && %SUCCEED% != true) {
                    window.parent.postMessage("Failed", "*");
                  }
                }, 100);
              };
              document.body.appendChild(i);
            </script>
                        
            """.Replace("%ORIGIN%", origin).Replace("%VALUE%", value).Replace("%SUCCEED%", shouldSucceed));
    }

    private static void EchoPolicy(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Type", "text/html");
        response.Set("Content-Security-Policy", request.First("policy") ?? string.Empty);
        response.SetText("<!DOCTYPE html><title>Echo.</title>");
    }

    private static void EchoPolicyMultiple(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Type", "text/html");
        foreach (var name in new[] { "policy", "policy2", "policy3" })
        {
            if (request.First(name) is { } policy)
                response.Append("Content-Security-Policy", policy);
        }

        response.SetText("""

            <!DOCTYPE html>
            <html>
            <head>
                <title>This page sets given CSP upon itself.</title>
            </head>
            <body>
                <script nonce="abc">
                    var response = {};
                    response["id"] = "%ID%";
                    response["loaded"] = true;
                    window.top.postMessage(response, '*');
                </script>
            </body>
            </html>

            """.Replace("%ID%", request.First("id") ?? string.Empty));
    }

    private static void NotEmbeddableFrame(ServerRequest request, ServerResponse response)
    {
        if (request.First("xFrameOptions") is { Length: > 0 } options)
            response.Append("X-Frame-Options", options);

        var header = request.First("reportOnly") == "true" ? "Content-Security-Policy-Report-Only" : "Content-Security-Policy";
        response.Append(header, "frame-ancestors 'none'; report-uri " + request.First("reportUriBase", string.Empty) + "/reporting/resources/report.py?op=put&reportID=" + request.First("reportID"));
        response.SetText("{}");
    }

    private static void SetCookie(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Type", "application/json");
        response.Set("Set-Cookie", $"{request.First("name")}={request.First("value", "1")}; Path={request.First("path")}; Expires=09 Jun {DateTime.UtcNow.Year + 1} 10:18:14 GMT");
        response.SetText("{}");
    }

    // 304-response.py: the first answer carries a policy for the nonce `abc`, a revalidation answers 304 with a different one.
    private static void NotModified(ServerRequest request, ServerResponse response)
    {
        const string Hash = "'sha256-IIB78ZS1RMMrAWpsLg/RrDbVPhI14rKm3sFOeKPYulw='";
        response.Set("Content-Type", "text/html");
        response.Set("Cache-Control", "private, max-age=0, must-revalidate");
        response.Set("ETag", "123456");
        if (request.Headers.TryGetValue("If-None-Match", out var match) && match.Length > 0)
        {
            response.Status = 304;
            response.Set("Content-Security-Policy", "script-src 'nonce-def' " + Hash);
            return;
        }

        response.Set("Content-Security-Policy", "script-src 'nonce-abc' " + Hash);
        response.SetText("""

            <!DOCTYPE html>
            <html>
            <head>
                <script>
                    window.addEventListener("securitypolicyviolation", function(e) {
                        top.postMessage(e.originalPolicy, '*');
                    });
                </script>
                <script nonce="abc">
                    top.postMessage('abc_executed', '*');
                </script>
                <script nonce="def">
                    top.postMessage('def_executed', '*');
                </script>
            </head>
            </html>

            """);
    }

    private static void ParsedPolicy(ServerRequest request, ServerResponse response)
    {
        var policy = request.First("policy") ?? string.Empty;
        response.Set("Content-Security-Policy", policy);
        Html(response, $$"""
            <!DOCTYPE html>
                    <html>
                    <head>
                      <title>CSP</title>
                    </head>
                    <body>
                      <p>{{policy}}</p>
                      <script>
                        // Attach the handlers before setting `src`, so a cached or
                        // quickly-blocked image can't fire load/error before they exist.
                        let img = document.createElement("img");
                        img.onload = img.onerror = (event) => {
                          window.parent.postMessage(event.type, '*');
                        };
                        img.src = "/content-security-policy/support/pass.png";
                        document.body.appendChild(img);
                      </script>
                    </body>
                    </html>

            """);
    }

    private static void EchoEvalWithPolicy(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Security-Policy", request.First("policy") ?? string.Empty);
        Html(response, """

            <!DOCTYPE html>
            <html>
            <script>
            function check_eval(context) {
              context.eval_check_variable = 0;
              try {
                id = context.eval("eval_check_variable + 1");
              } catch (e) {
                if (e instanceof EvalError) {
                  if (context.eval_check_variable === 0)
                    return "blocked";
                  else
                    return "EvalError exception, but eval was executed";
                } else {
                  return "Unexpected exception: " + e.message;
                }
              }
              return "allowed";
            }

            window.parent.postMessage({
              evalInIframe: check_eval(window),
              evalInParent: check_eval(parent),
            });
            </script>
            </html>

            """);
    }

    // referrer.py: a page that posts the Referer the request carried to its parent.
    private static void Referrer(ServerRequest request, ServerResponse response)
    {
        response.Set("Access-Control-Allow-Origin", "*");
        response.SetText($$"""

                <p id=referrer>{{(request.Headers.TryGetValue("Referer", out var referer) ? referer : string.Empty)}}</p>
                <script>
                  const referrer_text = referrer.textContent;
                  window.parent.postMessage(referrer_text, "*");
                </script>
                
            """);
    }

    private static void RefreshPolicy(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Type", "text/html");
        var body = "<!doctype html>";
        if (request.First("url") is { Length: > 0 } url)
        {
            response.Set("Refresh", "0; url=" + url);
            body += "Refreshing to " + url;
        }
        else
        {
            body += "Not refreshing";
        }

        response.Set("Referrer-Policy", request.First("policy", string.Empty)!);
        response.SetText(body);
    }

    private static void EmptyCoep(ServerRequest request, ServerResponse response)
    {
        response.Set("Content-Type", "text/html");
        foreach (var value in request.All("value"))
            response.Append("Cross-Origin-Embedder-Policy", value);
    }

    // COOP redirect.py: a redirect to whatever follows the first `?` of the request's own URL.
    private static void QueryRedirect(ServerRequest request, ServerResponse response)
    {
        var url = request.Url.OriginalString;
        response.Status = 302;
        response.Set("Location", url[(url.IndexOf('?') + 1)..]);
    }

    private static void CspSandbox(ServerRequest request, ServerResponse response)
    {
        if (request.First("coop") is { Length: > 0 } coop)
            response.Set("Cross-Origin-Opener-Policy", coop);

        if (request.First("coep") is { Length: > 0 } coep)
            response.Set("Cross-Origin-Embedder-Policy", coep);

        response.Set("Content-Security-Policy", "sandbox " + request.First("sandbox") + ";");
        response.SetText("""

            <!doctype html>
            <meta charset=utf-8>
            <script src="/common/get-host-info.sub.js"></script>
            <script src="/html/cross-origin-opener-policy/resources/fully-loaded.js"></script>
            <script>
              const params = new URL(location).searchParams;
              params.delete("sandbox");
              const navigate = params.get("navigate");
              if (navigate) {
                fullyLoaded().then(() => {
                  self.location = navigate;
                });
              } else {
                window.open(`/html/cross-origin-opener-policy/resources/coop-coep.py?${params}`);
              }
            </script>

            """);
    }
}
