namespace PeachBrackets.Scripting.Internal;

/// <summary>The script side of the Cookie Store API: <c>cookieStore</c>, <c>CookieStore</c> and <c>CookieChangeEvent</c>, over the host's cookie jar. Evaluated as a function of the global object and the native operation.</summary>
internal static class CookieStoreScripts
{
    public const string Source = """
        (function (global, cookies) {
            "use strict";
            function define(name, value) { Object.defineProperty(global, name, { value: value, writable: true, configurable: true }); }
            function CookieStore() { throw new TypeError("Illegal constructor"); }
            CookieStore.prototype = Object.create(EventTarget.prototype, { constructor: { value: CookieStore, writable: true, configurable: true } });
            Object.defineProperty(CookieStore.prototype, Symbol.toStringTag, { value: "CookieStore", configurable: true });

            function CookieChangeEvent(type, init) {
                if (arguments.length < 1) throw new TypeError("Failed to construct 'CookieChangeEvent': 1 argument required, but only 0 present.");
                var event = Reflect.construct(Event, [type, init], CookieChangeEvent);
                init = init || {};
                var changed = Object.freeze(Array.from(init.changed || [])), deleted = Object.freeze(Array.from(init.deleted || []));
                Object.defineProperty(event, "changed", { get: function () { return changed; }, enumerable: true, configurable: true });
                Object.defineProperty(event, "deleted", { get: function () { return deleted; }, enumerable: true, configurable: true });
                return event;
            }
            CookieChangeEvent.prototype = Object.create(Event.prototype, { constructor: { value: CookieChangeEvent, writable: true, configurable: true } });
            Object.defineProperty(CookieChangeEvent.prototype, Symbol.toStringTag, { value: "CookieChangeEvent", configurable: true });

            function run(work) {
                return new Promise(function (resolve, reject) {
                    try { resolve(work()); } catch (e) { reject(e); }
                });
            }
            function options(arg, key, name) {
                if (arg === undefined) return {};
                if (arg !== null && typeof arg === "object") return arg;
                var o = {}; o[key] = String(arg); return o;
            }
            function ask(op, o) {
                var text = cookies(op, JSON.stringify(o));
                return text === undefined ? undefined : JSON.parse(text);
            }
            function method(name, fn) { Object.defineProperty(CookieStore.prototype, name, { value: fn, writable: true, configurable: true, enumerable: true }); }
            method("get", function get(arg) {
                var self = this;
                if (!(self instanceof CookieStore)) return Promise.reject(new TypeError("Illegal invocation"));
                if (arguments.length < 1) return Promise.reject(new TypeError("Failed to execute 'get' on 'CookieStore': 1 argument required, but only 0 present."));
                return run(function () {
                    var o = options(arg, "name");
                    if (o.name === undefined && o.url === undefined) throw new TypeError("CookieStoreGetOptions must not be empty");
                    var found = ask("get", o);
                    return found.length ? found[0] : null;
                });
            });
            method("getAll", function getAll(arg) {
                if (!(this instanceof CookieStore)) return Promise.reject(new TypeError("Illegal invocation"));
                return run(function () { return ask("getAll", options(arg, "name")); });
            });
            method("set", function set(arg, value) {
                if (!(this instanceof CookieStore)) return Promise.reject(new TypeError("Illegal invocation"));
                if (arguments.length < 1) return Promise.reject(new TypeError("Failed to execute 'set' on 'CookieStore': 1 argument required, but only 0 present."));
                return run(function () {
                    var o = arg !== null && typeof arg === "object" ? Object.assign({}, arg) : { name: String(arg), value: String(value) };
                    if (o.expires instanceof Date) o.expires = o.expires.getTime();
                    if (o.name === undefined || o.value === undefined) throw new TypeError("The cookie needs a name and a value.");
                    ask("set", o);
                });
            });
            method("delete", function del(arg) {
                if (!(this instanceof CookieStore)) return Promise.reject(new TypeError("Illegal invocation"));
                if (arguments.length < 1) return Promise.reject(new TypeError("Failed to execute 'delete' on 'CookieStore': 1 argument required, but only 0 present."));
                return run(function () { ask("delete", options(arg, "name")); });
            });

            var store = new EventTarget();
            Object.setPrototypeOf(store, CookieStore.prototype);
            var listening = false, handler = null;
            function listen() {
                if (listening) return;
                listening = true;
                cookies("register", function (text) {
                    var d = JSON.parse(text);
                    store.dispatchEvent(new CookieChangeEvent("change", { changed: d.changed, deleted: d.deleted }));
                });
                cookies("listen", "{}");
            }
            var add = EventTarget.prototype.addEventListener;
            Object.defineProperty(store, "addEventListener", { value: function (type) { if (type === "change") listen(); return add.apply(this, arguments); }, writable: true, configurable: true });
            Object.defineProperty(CookieStore.prototype, "onchange", {
                get: function () { return handler; },
                set: function (fn) {
                    if (handler) this.removeEventListener("change", handler);
                    handler = typeof fn === "function" ? fn : null;
                    if (handler) this.addEventListener("change", handler);
                },
                enumerable: true, configurable: true
            });
            define("CookieStore", CookieStore);
            define("CookieChangeEvent", CookieChangeEvent);
            Object.defineProperty(global, "cookieStore", { value: store, enumerable: true, configurable: true });
        })
        """;
}
