using Jint;
using Jint.Native;
using Jint.Native.Object;
using PeachBrackets.Navigation;
using PeachBrackets.ScriptHosting;
using PeachBrackets.Security;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// The windows a page opens with <c>window.open</c>, as windows a script can use: the new context's document is fetched, checked against the opener policy
/// (<c>Cross-Origin-Opener-Policy</c>) and given an engine of its own that the opening page drives on its virtual clock, as it does a frame's. What the opener holds is a window proxy that keeps
/// answering when the popup navigates to another document.
/// </summary>
internal sealed partial class ScriptRuntime
{
    private readonly Dictionary<BrowsingContext, JsValue> _popupProxies = [];

    // The runtime whose list of children plays this popup's timers and messages (the one that opened it).
    private ScriptRuntime? _popupHost;

    // Whether window.open and navigation can give a popup an engine here.
    private bool CanRunPopups => _options.RunAuthorScripts && _frameScriptDepth < MaxFrameScriptDepth;

    /// <summary>Loads <paramref name="address"/> into a popup and starts its scripts; false when the sandbox forbids scripts there, so the popup stays a stand-in.</summary>
    private bool ShowInPopup(BrowsingContext popup, Uri? address, bool noReferrer)
    {
        var host = (popup.Owner as ScriptRuntime)?._popupHost ?? this;
        if (popup.Owner is ScriptRuntime previous && previous != this)
        {
            // The document being left says so and is dropped.
            host._frameRuntimes.Remove(previous);
            previous.UnloadPage();
        }

        ScriptNetworkResponse? response = null;
        if (address is { Scheme: "http" or "https" })
        {
            List<KeyValuePair<string, string>> requestHeaders = [];
            if (!noReferrer && Services.ReferrerFor(address, null) is { } referrer)
                requestHeaders.Add(new("Referer", referrer.AbsoluteUri));

            try
            {
                response = Services.SendAsync(new ScriptNetworkRequest("GET", address, requestHeaders, null)).AsTask().GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                response = null;
            }
        }

        var loadedFromAddress = response is { Status: >= 200 and < 300 } && address is not null;
        // A popup always has headers of its own (none, for a blank page), so it never reads the opener page's.
        var grouped = loadedFromAddress
            ? response!.Headers.GroupBy(h => h.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Select(h => h.Value).ToArray(), StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        // A redirect decides the address the document came from, and with it its origin and the opener check.
        var landed = loadedFromAddress ? response!.Url ?? address : null;
        // A page that could not be read (an error status, no answer) is a blank document of an origin of its own, never the opener's.
        var failed = address is { Scheme: "http" or "https" } && !loadedFromAddress;

        DomDocument loaded;
        if (loadedFromAddress)
        {
            var type = response!.Headers.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? "text/html";
            var text = System.Text.Encoding.UTF8.GetString(response.Body);
            var mime = type.Split(';')[0].Trim().ToLowerInvariant();
            loaded = mime.EndsWith("xml", StringComparison.Ordinal) ? ParseXml(text, mime) : ParseFramePage(text);
        }
        else
        {
            loaded = ParseFramePage(string.Empty);
            _blankDocuments.Add(loaded);
        }

        // The opener policies of the two documents decide whether the popup keeps its opener (a group switch cuts it off, and what the opener holds is a closed window).
        if (popup.Opener is { } opener && landed is not null)
        {
            var openerPolicy = (opener.Owner as ScriptRuntime)?.Services.OpenerPolicy ?? Services.OpenerPolicy;
            var openerAddress = (opener.Owner as ScriptRuntime)?.Services.SelfAddress ?? Services.SelfAddress;
            if (!CrossOriginPolicy.KeepsOpener(openerPolicy, openerAddress, CrossOriginPolicy.OpenerOf(grouped), landed))
                popup.SeverOpener();
        }

        var sandbox = popup.Sandboxing | (ContentSecurityPolicyList.Parse(grouped).Sandbox ?? SandboxingFlags.None);
        var origin = !Sandboxing.KeepsOrigin(sandbox) || failed ? ScriptOrigin.CreateOpaque() : landed is null ? PageOrigin : ScriptOrigin.Of(landed);
        _documentOrigins[loaded] = origin;

        var services = ServicesOf(loaded);
        services.DocumentAddress = landed;
        services.ResponseHeaders = grouped;
        services.BrowsingContext = popup;
        popup.Address = landed;
        popup.Sandboxing = sandbox;
        popup.Navigator = target => ShowInPopup(popup, target, noReferrer: false);

        if (!Sandboxing.AllowsScripts(sandbox))
        {
            popup.Owner = null;
            return false;
        }

        var child = new ScriptRuntime(services, _options, _cancellation)
        {
            NowMs = NowMs,
            _pageOrigin = origin,
            _popupHost = host,
        };
        services.HostState = child;
        child._viewports[loaded] = new ImageViewport(800, 600);
        if (landed is null)
            child._blankDocuments.Add(loaded);

        host._frameRuntimes.Add(child);
        child.RunAsync(playTimers: false).AsTask().GetAwaiter().GetResult();
        return true;
    }

    // The window of a popup as this page holds it: one object for as long as the popup lives, whatever document it shows.
    private JsValue PopupProxyOf(BrowsingContext popup)
    {
        if (_popupProxies.TryGetValue(popup, out var existing))
            return existing;

        var current = Js.Function(Engine, "currentPopup", 0, (_, _) => PopupWindowNow(popup));
        return _popupProxies[popup] = Engine.Evaluate("""
            (function (current) {
                function w() { return current(); }
                return new Proxy({}, {
                    get: function (t, k) { var o = w(); var v = Reflect.get(o, k, o); return typeof v === "function" && !/^[A-Z]/.test(String(k)) ? v.bind(o) : v; },
                    set: function (t, k, v) { var o = w(); return Reflect.set(o, k, v, o); },
                    has: function (t, k) { return Reflect.has(w(), k); },
                    deleteProperty: function (t, k) { return Reflect.deleteProperty(w(), k); },
                    ownKeys: function () { return Reflect.ownKeys(w()); },
                    getOwnPropertyDescriptor: function (t, k) { var d = Reflect.getOwnPropertyDescriptor(w(), k); if (d) d.configurable = true; return d; },
                    defineProperty: function (t, k, d) { return Reflect.defineProperty(w(), k, d); },
                    getPrototypeOf: function () { return Reflect.getPrototypeOf(w()); }
                });
            })
            """).AsObject().Call(JsValue.Undefined, [current]);
    }

    // The window behind a popup's proxy right now: its engine's window (walled when it is of another origin), or, once a group switch cut it off, one that says it is closed.
    private JsValue PopupWindowNow(BrowsingContext popup)
    {
        if (popup.Owner is not ScriptRuntime runtime || !popup.IsAuxiliary)
            return WindowOf(popup, standIn: true);

        if (popup.OpenerSevered && !popup.IsClosed)
            return Severed(popup);

        var window = (ObjectInstance)CrossConvert(runtime.Engine.Global, runtime, this);
        return ScriptOrigin.Same(runtime.PageOrigin, PageOrigin) ? window : CrossOriginWindow(window);
    }

    private JsValue Severed(BrowsingContext popup)
    {
        var stand = Js.NewObject(Engine);
        Js.Value(stand, "closed", Js.Bool(true));
        Js.Value(stand, "name", Js.Str(string.Empty));
        Js.Value(stand, "opener", JsValue.Null);
        foreach (var name in new[] { "close", "focus", "blur", "postMessage" })
            Js.Method(Engine, stand, name, 0, (_, _) => JsValue.Undefined);

        return stand;
    }
}
