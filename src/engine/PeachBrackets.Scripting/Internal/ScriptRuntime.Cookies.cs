using Jint;
using Jint.Native;
using Jint.Runtime;
using PeachBrackets.Cookies;
using PeachBrackets.Dom;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace PeachBrackets.Scripting.Internal;

// document.cookie and cookieStore: the page's cookie jar (PeachBrackets.Cookies.CookieJar, shared by the frames of the page and usable without any script) seen through a document.
internal sealed partial class ScriptRuntime
{
    // The origin a document of this page has, or null for one that is in no browsing context (a document a script made or parsed).
    private ScriptOrigin? OriginOfDocument(DomDocument document)
    {
        if (ReferenceEquals(document, Document))
            return PageOrigin;

        return _documentOrigins.TryGetValue(document, out var origin) ? origin : null;
    }

    private readonly Dictionary<DomDocument, ScriptOrigin> _documentOrigins = [];

    // The address a document's cookies are kept for: its own when it is a web address (a frame with no address of its own has its embedder's), and a stand-in host for a page the
    // host gave none, so a page with no address still has cookies of its own.
    private Uri CookieUrlOf(DomDocument document) =>
        ServicesOf(document).BaseUri is { IsAbsoluteUri: true, Scheme: "http" or "https" } address ? address : new Uri("http://localhost/");

    // The jar and address of a document that has cookies, or null for one in no browsing context; an opaque origin has none to reach (the specification throws a SecurityError).
    private (CookieJar Jar, Uri Url)? CookiesOf(DomDocument document)
    {
        if (OriginOfDocument(document) is not { } origin)
            return null;

        if (origin.Opaque)
            throw DomError("SecurityError", "The document is sandboxed and lacks the 'allow-same-origin' flag.");

        return (Services.Cookies, CookieUrlOf(document));
    }

    private string ReadCookies(DomDocument document) => CookiesOf(document) is { } cookies ? cookies.Jar.GetDocumentCookie(cookies.Url) : string.Empty;

    private void WriteCookie(DomDocument document, string text)
    {
        if (CookiesOf(document) is { } cookies)
            cookies.Jar.SetDocumentCookie(cookies.Url, text);
    }

    private CookieStore? _cookieStore;
    private JsValue _cookieChanged = JsValue.Undefined;

    // Written by hand rather than serialized, so it needs no reflection (the package must stay trimmable and AOT-safe).
    private static void WriteCookie(System.Text.Json.Utf8JsonWriter writer, CookieListItem item)
    {
        writer.WriteStartObject();
        writer.WriteString("name", item.Name);
        writer.WriteString("value", item.Value);
        writer.WriteString("domain", item.Domain);
        writer.WriteString("path", item.Path);
        if (item.Expires is { } expires)
            writer.WriteNumber("expires", expires.ToUnixTimeMilliseconds());
        else
            writer.WriteNull("expires");

        writer.WriteBoolean("secure", item.Secure);
        writer.WriteString("sameSite", item.SameSite.ToString().ToLowerInvariant());
        writer.WriteBoolean("partitioned", item.Partitioned);
        writer.WriteEndObject();
    }

    private static void WriteCookies(System.Text.Json.Utf8JsonWriter writer, IEnumerable<CookieListItem> items)
    {
        writer.WriteStartArray();
        foreach (var item in items)
            WriteCookie(writer, item);

        writer.WriteEndArray();
    }

    private static string JsonOfCookies(IEnumerable<CookieListItem> items)
    {
        using var stream = new System.IO.MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
            WriteCookies(writer, items);

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static string JsonOfChange(IEnumerable<CookieListItem> changed, IEnumerable<CookieListItem> deleted)
    {
        using var stream = new System.IO.MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("changed");
            WriteCookies(writer, changed);
            writer.WritePropertyName("deleted");
            WriteCookies(writer, deleted);
            writer.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    // What the script side of cookieStore calls: an operation and its arguments as JSON, answered as JSON. A failure is thrown as the error a script sees.
    private JsValue CookieStoreOperation(JsValue[] args)
    {
        var operation = Js.AsText(Js.Arg(args, 0));
        if (operation == "register")
        {
            _cookieChanged = Js.Arg(args, 1);
            return JsValue.Undefined;
        }

        var (jar, url) = CookiesOf(Document) ?? throw DomError("SecurityError", "The document has no cookies.");
        var store = _cookieStore ??= jar.CreateStore(url);
        if (operation == "listen")
        {
            store.Change += (_, change) =>
            {
                var text = JsonOfChange(change.Changed, change.Deleted);
                AddTimer(Js.Function(Engine, "cookieChange", 0, (_, _) =>
                {
                    if (!_cookieChanged.IsUndefined())
                        Call(_cookieChanged, JsValue.Undefined, Js.Str(text));

                    return JsValue.Undefined;
                }), 0, [], repeat: false, frame: false);
            };
            return JsValue.Undefined;
        }

        using var request = JsonDocument.Parse(Js.AsText(Js.Arg(args, 1)));
        var root = request.RootElement;
        string? Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        bool Flag(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
        try
        {
            switch (operation)
            {
                case "getAll":
                case "get":
                {
                    Uri? target = null;
                    if (Text("url") is { } address)
                    {
                        if (!Uri.TryCreate(url, address, out target))
                            throw new ArgumentException("The url is not valid.");

                        // The specification: the url is the document's own, with a path under it, and has the document's origin.
                        if (!string.Equals(target.GetLeftPart(UriPartial.Authority), url.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
                            throw new ArgumentException("The url's origin is not the document's.");
                    }

                    var options = new CookieStoreGetOptions { Name = Text("name"), Url = target };
                    var found = store.GetAllAsync(options).AsTask().GetAwaiter().GetResult();
                    return Js.Str(JsonOfCookies(operation == "get" ? found.Take(1) : found));
                }
                case "set":
                {
                    var init = new CookieInit
                    {
                        Name = Text("name") ?? string.Empty,
                        Value = Text("value") ?? string.Empty,
                        Domain = Text("domain"),
                        Path = Text("path") ?? "/",
                        Partitioned = Flag("partitioned"),
                        SameSite = Text("sameSite")?.ToLowerInvariant() switch { "lax" => CookieSameSite.Lax, "none" => CookieSameSite.None, _ => CookieSameSite.Strict },
                    };
                    if (root.TryGetProperty("expires", out var expires) && expires.ValueKind == JsonValueKind.Number)
                        init.Expires = DateTimeOffset.FromUnixTimeMilliseconds((long)expires.GetDouble());

                    store.SetAsync(init).AsTask().GetAwaiter().GetResult();
                    return JsValue.Undefined;
                }
                case "delete":
                    store.DeleteAsync(new CookieStoreDeleteOptions { Name = Text("name") ?? string.Empty, Domain = Text("domain"), Path = Text("path") ?? "/", Partitioned = Flag("partitioned") }).AsTask().GetAwaiter().GetResult();
                    return JsValue.Undefined;
                default:
                    return JsValue.Undefined;
            }
        }
        catch (ArgumentException error)
        {
            throw TypeError(error.Message);
        }
    }

    private void InstallCookieStore() =>
        Engine.Evaluate(CookieStoreScripts.Source).Call(JsValue.Undefined, [Engine.Global, Js.Function(Engine, "cookies", 2, (_, args) => CookieStoreOperation(args))]);
}
