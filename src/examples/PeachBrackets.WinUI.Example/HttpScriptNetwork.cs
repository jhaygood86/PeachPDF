using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Http;
using PeachBrackets.ScriptHosting;

namespace PeachBrackets.WinUI.Example;

/// <summary>What the pages' scripts reach the network with in this demo: an <see cref="HttpClient"/> that sends every method, header and body, an <c>Origin</c> for a
/// request a browser would give one, and keeps cookies for the run.</summary>
internal sealed class HttpScriptNetwork : IScriptNetwork
{
    private static readonly CookieContainer Cookies = new();
    private static readonly HttpClient Following = Make(true);
    private static readonly HttpClient Manual = Make(false);

    private static HttpClient Make(bool follow) => new(new HttpClientHandler
    {
        AllowAutoRedirect = follow,
        AutomaticDecompression = DecompressionMethods.All,
        CookieContainer = Cookies,
        UseCookies = true,
    })
    { Timeout = TimeSpan.FromSeconds(20) };

    // PEACH_NET_LOG=<file> appends a line for every request the scripts make: when it started, how it ended and how long it took.
    private static readonly string? LogPath = Environment.GetEnvironmentVariable("PEACH_NET_LOG");
    private static readonly object LogLock = new();

    private static void Log(string line)
    {
        if (LogPath is null)
            return;

        lock (LogLock)
            File.AppendAllText(LogPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + line + Environment.NewLine);
    }

    public async ValueTask<ScriptNetworkResponse?> SendAsync(ScriptNetworkRequest request, CancellationToken cancellationToken = default)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Log($"START {request.Method} {request.Url}");
        var result = await SendCoreAsync(request, cancellationToken);
        Log($"END   {request.Method} {(result is null ? "FAILED" : result.Status.ToString())} {watch.ElapsedMilliseconds} ms {(result?.Body.Length ?? 0)} bytes {request.Url}");
        // PEACH_NET_LOG_BODY=<text> also logs the start of the body of a response from any address containing it.
        if (result is not null && Environment.GetEnvironmentVariable("PEACH_NET_LOG_BODY") is { Length: > 0 } wanted && request.Url.AbsoluteUri.Contains(wanted, StringComparison.OrdinalIgnoreCase))
        {
            var text = System.Text.Encoding.UTF8.GetString(result.Body);
            Log("BODY  " + request.Url.AbsoluteUri[..Math.Min(request.Url.AbsoluteUri.Length, 120)] + " => " + text[..Math.Min(text.Length, 6000)].ReplaceLineEndings(" "));
        }
        return result;
    }

    private static async ValueTask<ScriptNetworkResponse?> SendCoreAsync(ScriptNetworkRequest request, CancellationToken cancellationToken)
    {
        try
        {
            using var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
            if (request.Body is { } body)
                message.Content = new ByteArrayContent(body);

            var hasUserAgent = false;
            var hasOrigin = false;
            foreach (var (name, value) in request.Headers)
            {
                hasUserAgent |= name.Equals("user-agent", StringComparison.OrdinalIgnoreCase);
                hasOrigin |= name.Equals("origin", StringComparison.OrdinalIgnoreCase);
                if (!message.Headers.TryAddWithoutValidation(name, value))
                {
                    message.Content ??= new ByteArrayContent([]);
                    message.Content.Headers.TryAddWithoutValidation(name, value);
                }
            }

            if (!hasUserAgent)
                message.Headers.TryAddWithoutValidation("User-Agent", PeachBrackets.HostResourceLoader.UserAgent);

            if (request.Referrer is { Length: > 0 } referrer && Uri.TryCreate(referrer, UriKind.Absolute, out var page))
            {
                message.Headers.Referrer = page;
                var pageOrigin = page.GetLeftPart(UriPartial.Authority);
                var crossOrigin = !string.Equals(pageOrigin, request.Url.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
                if (!hasOrigin && (crossOrigin || (request.Method is not ("GET" or "HEAD"))))
                    message.Headers.TryAddWithoutValidation("Origin", pageOrigin);
            }

            using var response = await (request.FollowRedirects ? Following : Manual).SendAsync(message, HttpCompletionOption.ResponseContentRead, cancellationToken);
            var headers = response.Headers.Concat(response.Content.Headers).SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList();
            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
            return new ScriptNetworkResponse((int)response.StatusCode, response.ReasonPhrase ?? string.Empty, headers, bytes, response.RequestMessage?.RequestUri ?? request.Url);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}
