namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// Web Storage (<c>localStorage</c> and <c>sessionStorage</c>, which keep their items for as long as the document lives: nothing is written anywhere) and the
/// random part of Web Crypto (<c>crypto.getRandomValues</c> and <c>crypto.randomUUID</c>, whose bytes come from the platform's cryptographic generator through
/// the native function it is given). Evaluated as a function of the global object and that native function.
/// </summary>
internal static class StorageScripts
{
    public const string Source = """
        (function (global, randomBytes, store) {
            "use strict";

            function define(name, value) {
                Object.defineProperty(global, name, { value: value, writable: true, configurable: true });
            }

            // ---------------------------------------------------------------- Web Storage
            var IllegalToken = {};
            function Storage(token) {
                if (token !== IllegalToken) throw new TypeError("Illegal constructor");
            }
            // The items are the host's, kept by origin (and, for session storage, by browsing context): the frames of one origin share them, and a document with an
            // opaque origin cannot reach any (the host throws the SecurityError).
            var items = new WeakMap();
            function backing(kind) {
                return {
                    has: function (k) { return store("has", kind, k) === true; },
                    get: function (k) { return store("get", kind, k); },
                    set: function (k, v) { store("set", kind, k, v); return this; },
                    delete: function (k) { store("remove", kind, k); },
                    clear: function () { store("clear", kind); },
                    keys: function () { return store("keys", kind); },
                    get size() { return store("length", kind); }
                };
            }
            function itemsOf(storage) {
                var map = items.get(storage);
                if (!map) throw new TypeError("Illegal invocation");
                return map;
            }
            var proto = Storage.prototype;
            function method(name, length, fn) {
                Object.defineProperty(proto, name, { value: fn, writable: true, configurable: true, enumerable: true });
            }
            method("getItem", 1, function getItem(key) {
                if (arguments.length < 1) throw new TypeError("1 argument required, but only 0 present.");
                var map = itemsOf(this); key = String(key);
                return map.has(key) ? map.get(key) : null;
            });
            method("setItem", 2, function setItem(key, value) {
                if (arguments.length < 2) throw new TypeError("2 arguments required, but only " + arguments.length + " present.");
                itemsOf(this).set(String(key), String(value));
            });
            method("removeItem", 1, function removeItem(key) {
                if (arguments.length < 1) throw new TypeError("1 argument required, but only 0 present.");
                itemsOf(this).delete(String(key));
            });
            method("clear", 0, function clear() { itemsOf(this).clear(); });
            method("key", 1, function key(index) {
                if (arguments.length < 1) throw new TypeError("1 argument required, but only 0 present.");
                var keys = itemsOf(this).keys(), i = index >>> 0;
                return i < keys.length ? keys[i] : null;
            });
            Object.defineProperty(proto, "length", { get: function () { return itemsOf(this).size; }, enumerable: true, configurable: true });
            Object.defineProperty(proto, Symbol.toStringTag, { value: "Storage", configurable: true });
            define("Storage", Storage);

            // An item is a property of the storage as well as what getItem answers: storage.name, storage["name"] = value, delete storage.name.
            function makeStorage(kind) {
                var target = Object.create(proto);
                items.set(target, backing(kind));
                return new Proxy(target, {
                    get: function (t, p, receiver) {
                        if (typeof p === "string" && !(p in t)) { var map = items.get(t); return map.has(p) ? map.get(p) : undefined; }
                        var value = Reflect.get(t, p, t);
                        return typeof value === "function" ? value.bind(t) : value;
                    },
                    set: function (t, p, value) {
                        if (typeof p !== "string") return false;
                        if (p in t) return false;
                        items.get(t).set(p, String(value));
                        return true;
                    },
                    has: function (t, p) { return (typeof p === "string" && items.get(t).has(p)) || p in t; },
                    deleteProperty: function (t, p) { if (typeof p === "string") items.get(t).delete(p); return true; },
                    ownKeys: function (t) { return items.get(t).keys(); },
                    getOwnPropertyDescriptor: function (t, p) {
                        if (typeof p === "string" && items.get(t).has(p))
                            return { value: items.get(t).get(p), writable: true, enumerable: true, configurable: true };
                        return undefined;
                    },
                    getPrototypeOf: function () { return proto; }
                });
            }
            var made = {};
            ["localStorage", "sessionStorage"].forEach(function (name) {
                Object.defineProperty(global, name, {
                    get: function () { store("check", name); return made[name] || (made[name] = makeStorage(name)); },
                    enumerable: true, configurable: true
                });
            });

            // ---------------------------------------------------------------- Web Crypto (the random part)
            function Crypto() { throw new TypeError("Illegal constructor"); }
            var cryptoProto = Crypto.prototype;
            Object.defineProperty(cryptoProto, "getRandomValues", {
                value: function getRandomValues(array) {
                    if (!ArrayBuffer.isView(array) || array instanceof DataView || array instanceof Float32Array || array instanceof Float64Array)
                        throw new TypeError("The data argument must be an integer-type TypedArray");
                    if (array.byteLength > 65536)
                        throw new DOMException("The ArrayBufferView's byte length (" + array.byteLength + ") exceeds the number of bytes of entropy available via this API (65536).", "QuotaExceededError");
                    var bytes = randomBytes(array.byteLength), view = new Uint8Array(array.buffer, array.byteOffset, array.byteLength);
                    for (var i = 0; i < bytes.length; i++) view[i] = bytes[i];
                    return array;
                }, writable: true, configurable: true, enumerable: true
            });
            Object.defineProperty(cryptoProto, "randomUUID", {
                value: function randomUUID() {
                    var b = randomBytes(16);
                    b[6] = (b[6] & 0x0f) | 0x40; b[8] = (b[8] & 0x3f) | 0x80;
                    var hex = b.map(function (x) { return (x + 256).toString(16).slice(1); }).join("");
                    return hex.slice(0, 8) + "-" + hex.slice(8, 12) + "-" + hex.slice(12, 16) + "-" + hex.slice(16, 20) + "-" + hex.slice(20);
                }, writable: true, configurable: true, enumerable: true
            });
            Object.defineProperty(cryptoProto, Symbol.toStringTag, { value: "Crypto", configurable: true });
            define("Crypto", Crypto);
            Object.defineProperty(global, "crypto", { value: Object.create(cryptoProto), enumerable: true, configurable: true });
        })
        """;
}
