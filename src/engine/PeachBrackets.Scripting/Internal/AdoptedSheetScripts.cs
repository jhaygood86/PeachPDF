namespace PeachBrackets.Scripting.Internal;

/// <summary>Constructed style sheets (<c>new CSSStyleSheet()</c>) and <c>adoptedStyleSheets</c> on a document and a shadow root: the sheets' text is handed to the engine, which applies it after the tree's own sheets.</summary>
internal static class AdoptedSheetScripts
{
    public const string Source = """
        (function (global, native) {
            "use strict";
            var owners = [];
            var adopted = new WeakMap();
            function splitRules(text) {
                var rules = [], depth = 0, start = 0;
                for (var i = 0; i < text.length; i++) {
                    var c = text[i];
                    if (c === "{") depth++;
                    else if (c === "}") { depth--; if (depth === 0) { rules.push(text.slice(start, i + 1).trim()); start = i + 1; } }
                    else if (c === ";" && depth === 0) { rules.push(text.slice(start, i + 1).trim()); start = i + 1; }
                }
                var rest = text.slice(start).trim();
                if (rest) rules.push(rest);
                return rules.filter(function (r) { return r.length > 0; });
            }
            function sync() {
                owners.forEach(function (owner) {
                    var sheets = adopted.get(owner) || [];
                    native.setAdopted(owner, sheets.map(function (s) { return s._rules.join("\n"); }));
                });
            }
            function CSSStyleSheet(options) {
                if (!(this instanceof CSSStyleSheet)) throw new TypeError("Failed to construct 'CSSStyleSheet': Please use the 'new' operator.");
                this._rules = [];
            }
            Object.defineProperties(CSSStyleSheet.prototype, {
                cssRules: { get: function () { return this._rules.map(function (t) { return { cssText: t }; }); }, enumerable: true, configurable: true },
                rules: { get: function () { return this.cssRules; }, enumerable: true, configurable: true },
                replaceSync: { value: function replaceSync(text) { this._rules = splitRules(String(text)); sync(); }, writable: true, configurable: true },
                replace: { value: function replace(text) { this.replaceSync(text); return Promise.resolve(this); }, writable: true, configurable: true },
                insertRule: { value: function insertRule(rule, index) {
                    index = index === undefined ? 0 : index;
                    if (index > this._rules.length) throw new DOMException("The index provided is larger than the number of rules.", "IndexSizeError");
                    this._rules.splice(index, 0, String(rule)); sync(); return index;
                }, writable: true, configurable: true },
                deleteRule: { value: function deleteRule(index) {
                    if (index >= this._rules.length) throw new DOMException("The index provided is larger than the number of rules.", "IndexSizeError");
                    this._rules.splice(index, 1); sync();
                }, writable: true, configurable: true }
            });
            Object.defineProperty(CSSStyleSheet.prototype, Symbol.toStringTag, { value: "CSSStyleSheet", configurable: true });
            Object.defineProperty(global, "CSSStyleSheet", { value: CSSStyleSheet, writable: true, configurable: true });

            function install(proto) {
                Object.defineProperty(proto, "adoptedStyleSheets", {
                    get: function () { return (adopted.get(this) || []).slice(); },
                    set: function (value) {
                        var list = Array.prototype.slice.call(value);
                        list.forEach(function (s) { if (!(s instanceof CSSStyleSheet)) throw new TypeError("Failed to set the 'adoptedStyleSheets' property: Failed to convert value to 'CSSStyleSheet'."); });
                        adopted.set(this, list);
                        if (owners.indexOf(this) < 0) owners.push(this);
                        sync();
                    },
                    enumerable: true, configurable: true
                });
            }
            install(Object.getPrototypeOf(global.document));
            install(global.ShadowRoot.prototype);
        })
        """;
}
