namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// <c>FontFace</c> and <c>FontFaceSet</c> (<c>document.fonts</c>) of the CSS Font Loading standard. A face's <c>load()</c> reads its source and gives the
/// font to the document's render context under the face's family, so what is laid out afterwards (a script's own layout reads included) can use it.
/// Evaluated the first time a script names <c>FontFace</c>, <c>FontFaceSet</c> or <c>document.fonts</c>; the expression it holds is a function taking
/// the native object (<c>register(family, url)</c> and <c>registerBytes(family, binaryString)</c>, both answering whether the font was usable).
/// </summary>
internal static class FontScripts
{
    public const string Source = """
        (function (native) {
            var states = new WeakMap();
            function stateOf(face) {
                var state = states.get(face);
                if (!state) throw new TypeError("Illegal invocation");
                return state;
            }
            function binaryString(source) {
                var bytes = source instanceof ArrayBuffer ? new Uint8Array(source) : new Uint8Array(source.buffer, source.byteOffset, source.byteLength);
                var text = "";
                for (var i = 0; i < bytes.length; i += 8192) text += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192));
                return text;
            }
            function firstUrl(text) {
                var match = /url\(\s*(?:"([^"]*)"|'([^']*)'|([^)\s]*))\s*\)/i.exec(text);
                return match ? (match[1] !== undefined ? match[1] : match[2] !== undefined ? match[2] : match[3]) : null;
            }
            function settle(face, state, ok, what) {
                if (ok) {
                    state.status = "loaded";
                    state.resolve(face);
                } else {
                    state.status = "error";
                    state.reject(new DOMException(what, "NetworkError"));
                }
            }
            var descriptorDefaults = {
                style: "normal", weight: "normal", stretch: "normal", unicodeRange: "U+0-10FFFF", variant: "normal", featureSettings: "normal",
                variationSettings: "normal", display: "auto", ascentOverride: "normal", descentOverride: "normal", lineGapOverride: "normal", sizeAdjust: "100%"
            };
            function FontFace(family, source, descriptors) {
                if (new.target === undefined) throw new TypeError("Failed to construct 'FontFace': Please use the 'new' operator, this DOM object constructor cannot be called as a function.");
                if (arguments.length < 2) throw new TypeError("Failed to construct 'FontFace': 2 arguments required, but only " + arguments.length + " present.");
                var d = descriptors || {};
                var state = { family: String(family), source: source, status: "unloaded" };
                Object.keys(descriptorDefaults).forEach(function (name) { state[name] = d[name] === undefined ? descriptorDefaults[name] : String(d[name]); });
                state.loaded = new Promise(function (resolve, reject) { state.resolve = resolve; state.reject = reject; });
                state.loaded.catch(function () { });
                states.set(this, state);
                if (typeof source !== "string") {
                    if (!(source instanceof ArrayBuffer) && !ArrayBuffer.isView(source))
                        throw new TypeError("Failed to construct 'FontFace': The source is not a string, an ArrayBuffer or an ArrayBuffer view.");
                    state.status = "loading";
                    settle(this, state, native.registerBytes(state.family, binaryString(source)), "The font data could not be used.");
                } else if (firstUrl(source) === null) {
                    state.status = "error";
                    state.reject(new DOMException("The source is not a valid font source.", "SyntaxError"));
                }
            }
            FontFace.prototype = Object.create(Object.prototype, { constructor: { value: FontFace, writable: true, configurable: true } });
            Object.defineProperty(FontFace.prototype, Symbol.toStringTag, { value: "FontFace", configurable: true });
            function property(name, writable) {
                Object.defineProperty(FontFace.prototype, name, {
                    get: function () { return stateOf(this)[name]; },
                    set: writable ? function (value) { stateOf(this)[name] = String(value); } : undefined,
                    enumerable: true, configurable: true
                });
            }
            property("family", true);
            Object.keys(descriptorDefaults).forEach(function (name) { property(name, true); });
            property("status", false);
            Object.defineProperty(FontFace.prototype, "loaded", { get: function () { return stateOf(this).loaded; }, enumerable: true, configurable: true });
            Object.defineProperty(FontFace.prototype, "load", {
                value: function load() {
                    var state = stateOf(this);
                    if (state.status === "unloaded") {
                        state.status = "loading";
                        var url = firstUrl(state.source);
                        settle(this, state, native.register(state.family, url), "The font at '" + url + "' could not be loaded.");
                    }
                    return state.loaded;
                },
                writable: true, enumerable: true, configurable: true
            });

            var members = [];
            function FontFaceSet() { throw new TypeError("Illegal constructor"); }
            FontFaceSet.prototype = Object.create(EventTarget.prototype, { constructor: { value: FontFaceSet, writable: true, configurable: true } });
            var set = Object.create(FontFaceSet.prototype);
            function familiesOf(font) {
                var found = [];
                var re = /"([^"]*)"|'([^']*)'|([A-Za-z_][\w-]*)/g, match;
                while ((match = re.exec(String(font))) !== null) found.push((match[1] !== undefined ? match[1] : match[2] !== undefined ? match[2] : match[3]).toLowerCase());
                return found;
            }
            function matching(font) {
                var names = familiesOf(font);
                return members.filter(function (face) { return names.indexOf(face.family.toLowerCase()) >= 0; });
            }
            var ready = Promise.resolve(set);
            function method(name, fn) { Object.defineProperty(FontFaceSet.prototype, name, { value: fn, writable: true, enumerable: true, configurable: true }); }
            function getter(name, fn) { Object.defineProperty(FontFaceSet.prototype, name, { get: fn, enumerable: true, configurable: true }); }
            getter("size", function () { return members.length; });
            getter("status", function () { return "loaded"; });
            getter("ready", function () { return ready; });
            ["onloading", "onloadingdone", "onloadingerror"].forEach(function (name) { set[name] = null; });
            method("add", function add(face) {
                if (!(face instanceof FontFace)) throw new TypeError("Failed to execute 'add' on 'FontFaceSet': parameter 1 is not of type 'FontFace'.");
                if (members.indexOf(face) < 0) members.push(face);
                return set;
            });
            method("delete", function (face) { var i = members.indexOf(face); if (i < 0) return false; members.splice(i, 1); return true; });
            method("has", function has(face) { return members.indexOf(face) >= 0; });
            method("clear", function clear() { members.length = 0; });
            method("load", function load(font) { return Promise.all(matching(font).map(function (f) { return f.load(); })); });
            method("check", function check(font) { return matching(font).every(function (f) { return f.status === "loaded"; }); });
            method("forEach", function forEach(callback, thisArg) { members.slice().forEach(function (f) { callback.call(thisArg, f, f, set); }); });
            method("entries", function entries() { return members.map(function (f) { return [f, f]; })[Symbol.iterator](); });
            method("keys", function keys() { return members.slice()[Symbol.iterator](); });
            method("values", function values() { return members.slice()[Symbol.iterator](); });
            Object.defineProperty(FontFaceSet.prototype, Symbol.iterator, { value: FontFaceSet.prototype.values, writable: true, configurable: true });
            Object.defineProperty(FontFaceSet.prototype, Symbol.toStringTag, { value: "FontFaceSet", configurable: true });
            return { FontFace: FontFace, FontFaceSet: FontFaceSet, set: set };
        })
        """;
}
