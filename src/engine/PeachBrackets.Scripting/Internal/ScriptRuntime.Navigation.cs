using Jint;
using Jint.Native;
using Jint.Native.Object;
using PeachBrackets.ScriptHosting;
using System;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// <c>location</c> and <c>history</c> of the page's window, over the engine's own <see cref="PeachBrackets.Navigation.SessionHistory"/> (<c>HtmlDocument.History</c>): the entries live there,
/// so a host that never runs a script sees the same history, and a traversal made from either side fires <c>popstate</c> and <c>hashchange</c> here.
/// </summary>
internal sealed partial class ScriptRuntime
{
    private JsValue _traversalHandler = JsValue.Undefined;
    private bool _traversalSubscribed;

    private void InstallNavigation()
    {
        var history = Services.History;
        var bridge = Js.NewObject(Engine);
        // A blank document (a popup nothing was loaded into) has no address of its own.
        Js.Method(Engine, bridge, "current", 0, (_, _) => Js.Str(_blankDocuments.Contains(Document) ? "about:blank" : history.Current.Address.AbsoluteUri));
        Js.Method(Engine, bridge, "key", 0, (_, _) => Js.Num(history.Current.Key));
        // The state of an entry is kept on the entry as JSON text, so a page loaded again for that entry (a traversal across documents) reads it back.
        Js.Method(Engine, bridge, "setState", 1, (_, args) =>
        {
            history.Current.State = Js.Arg(args, 0) is { } text && text.IsString() ? text.AsString() : null;
            return JsValue.Undefined;
        });
        Js.Method(Engine, bridge, "getState", 1, (_, args) => history.Current.State is string stored ? Js.Str(stored) : JsValue.Null);
        Js.Method(Engine, bridge, "length", 0, (_, _) => Js.Num(history.Length));
        Js.Method(Engine, bridge, "push", 1, (_, args) => Js.Num(history.PushState(new Uri(Js.AsText(Js.Arg(args, 0)), UriKind.Absolute)).Key));
        Js.Method(Engine, bridge, "replace", 1, (_, args) => Js.Num(history.ReplaceState(new Uri(Js.AsText(Js.Arg(args, 0)), UriKind.Absolute)).Key));
        Js.Method(Engine, bridge, "go", 1, (_, args) =>
        {
            var delta = Js.Arg(args, 0);
            history.Go(delta.IsNumber() && !double.IsNaN(delta.AsNumber()) ? (int)Math.Clamp(delta.AsNumber(), int.MinValue, int.MaxValue) : 0);
            return JsValue.Undefined;
        });
        Js.Method(Engine, bridge, "navigate", 2, (_, args) =>
        {
            // A frame goes to the address inside the page around it; the page itself only says it wants to go, and the host loads.
            if (_framesParent is not null && _frameElementNode is not null)
            {
                _framesParent._frameNavigator?.Invoke(_frameElementNode, Js.AsText(Js.Arg(args, 0)));
                return JsValue.Undefined;
            }

            // The page's own context decides (and a host or the document's NavigationRequested loads); without one the request goes to the host as before.
            var replace = Js.Arg(args, 1).IsBoolean() && Js.Arg(args, 1).AsBoolean();
            if (Uri.TryCreate(Js.AsText(Js.Arg(args, 0)), UriKind.Absolute, out var address) && address.Scheme != "javascript"
                && Services.BrowsingContext.Navigate("_self", address, userActivated: false, replace) == PeachBrackets.Navigation.NavigationOutcome.Navigated)
            {
                return JsValue.Undefined;
            }

            if (Services.Document.DocumentElement is { } source)
                Services.RequestNavigation(new ScriptNavigation(Js.AsText(Js.Arg(args, 0)), "_self", Js.Arg(args, 1).IsBoolean() && Js.Arg(args, 1).AsBoolean() ? "replace" : string.Empty, source));

            return JsValue.Undefined;
        });
        Js.Method(Engine, bridge, "onTraversal", 1, (_, args) =>
        {
            _traversalHandler = Js.Arg(args, 0);
            if (!_traversalSubscribed)
            {
                _traversalSubscribed = true;
                history.Traversed += traversal =>
                {
                    if (_traversalHandler is Jint.Native.Function.Function handler)
                        handler.Call(JsValue.Undefined, [Js.Num(traversal.To.Key), Js.Str(traversal.From.Address.AbsoluteUri), Js.Str(traversal.To.Address.AbsoluteUri), Js.Bool(traversal.FragmentOnly)]);
                };
            }

            return JsValue.Undefined;
        });

        Engine.Evaluate(NavigationScript).AsObject().Call(JsValue.Undefined, [bridge, Engine.Global]);
    }

    private const string NavigationScript = """
        (function (n, window) {
            var states = {};
            var scrollRestoration = "auto";

            function parse(value) {
                try { return new URL(String(value), n.current()); }
                catch (e) { throw new DOMException("'" + value + "' cannot be parsed as a URL.", "SyntaxError"); }
            }
            function withoutFragment(u) { var c = new URL(u); c.hash = ""; return c.href; }
            function later(fn) { window.setTimeout(fn, 0); }

            function navigate(value, replace) {
                var target = parse(value);
                var current = n.current();
                if (withoutFragment(target) !== withoutFragment(current)) { n.navigate(target.href, replace); return; }
                if (target.href === current) return;
                // A change of the fragment alone keeps the document: it is an entry of the history (or the entry itself, for replace()) and a hashchange.
                var oldURL = current;
                if (replace) n.replace(target.href); else n.push(target.href);
                later(function () { window.dispatchEvent(Object.assign(new Event("hashchange"), { oldURL: oldURL, newURL: target.href })); });
            }

            var location = {};
            ["origin", "protocol", "host", "hostname", "port", "pathname", "search"].forEach(function (key) {
                Object.defineProperty(location, key, { get: function () { var u = new URL(n.current()); return u.protocol === "about:" && key === "origin" ? "null" : u[key]; }, enumerable: true });
            });
            Object.defineProperty(location, "href", { get: function () { return n.current(); }, set: function (v) { navigate(v, false); }, enumerable: true });
            Object.defineProperty(location, "hash", {
                get: function () { return new URL(n.current()).hash; },
                set: function (v) { var u = new URL(n.current()); u.hash = String(v); navigate(u.href, false); },
                enumerable: true
            });
            location.assign = function assign(v) { navigate(v, false); };
            location.replace = function replace(v) { navigate(v, true); };
            location.reload = function reload() { };
            Object.defineProperty(location, "toString", { value: function () { return n.current(); } });
            Object.defineProperty(window, "location", { get: function () { return location; }, set: function (v) { navigate(v, false); }, enumerable: true, configurable: true });

            var history = {};
            Object.defineProperty(history, "length", { get: function () { return n.length(); }, enumerable: true });
            Object.defineProperty(history, "state", { get: function () { return readState(n.key()); }, enumerable: true });
            Object.defineProperty(history, "scrollRestoration", {
                get: function () { return scrollRestoration; },
                set: function (v) { v = String(v); if (v === "auto" || v === "manual") scrollRestoration = v; },
                enumerable: true
            });

            function readState(key) {
                var s = states[key];
                if (s !== undefined) return s;
                var stored = n.getState();
                if (stored === null) return null;
                try { return (states[key] = JSON.parse(stored)); } catch (e) { return null; }
            }
            function keepState(key, value) {
                states[key] = value;
                var text;
                try { text = JSON.stringify(value); } catch (e) { text = undefined; }
                n.setState(text === undefined ? null : text);
            }
            function change(replace, state, title, url) {
                var cloned = state === undefined ? null : structuredClone(state);
                if (url !== undefined && url !== null) {
                    var target = parse(url);
                    var current = new URL(n.current());
                    // Only the path, query and fragment may change: a page cannot claim an address of another origin.
                    if (target.protocol !== current.protocol || target.host !== current.host || (target.protocol !== "http:" && target.protocol !== "https:" && target.href !== current.href))
                        throw new DOMException("A history state object with URL '" + target.href + "' cannot be created in a document with origin '" + (current.origin) + "' and URL '" + current.href + "'.", "SecurityError");
                    var key = replace ? n.replace(target.href) : n.push(target.href);
                    keepState(key, cloned);
                } else {
                    var kept = replace ? n.key() : n.push(n.current());
                    keepState(kept, cloned);
                }
            }
            history.pushState = function pushState(state, title, url) { change(false, state, title, url); };
            history.replaceState = function replaceState(state, title, url) { change(true, state, title, url); };
            history.go = function go(delta) { n.go(Number(delta) || 0); };
            history.back = function back() { n.go(-1); };
            history.forward = function forward() { n.go(1); };
            Object.defineProperty(window, "history", { value: history, enumerable: true, configurable: true });

            n.onTraversal(function (key, from, to, fragmentOnly) {
                later(function () {
                    window.dispatchEvent(Object.assign(new Event("popstate"), { state: readState(key) }));
                    if (fragmentOnly) window.dispatchEvent(Object.assign(new Event("hashchange"), { oldURL: from, newURL: to }));
                });
            });
        })
        """;
}
