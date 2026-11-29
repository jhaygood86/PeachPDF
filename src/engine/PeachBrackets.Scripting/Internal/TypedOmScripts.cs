namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// The part of the CSS Typed OM that scripts reach for: <c>element.attributeStyleMap</c> (a <c>StylePropertyMap</c> over the element's <c>style</c> attribute),
/// the values it holds (<c>CSSStyleValue</c>, <c>CSSKeywordValue</c>, <c>CSSUnitValue</c>) and the <c>CSS.px()</c>-style factories. It reads and writes the
/// element's inline style, so the two stay one thing. Evaluated the first time a script names one of them; the expression is a function that takes the
/// element's inline style as a function of the element and answers the API.
/// </summary>
internal static class TypedOmScripts
{
    public const string Source = """
        (function () {
            var units = ["number", "percent", "em", "ex", "ch", "rem", "vw", "vh", "vmin", "vmax", "cm", "mm", "in", "pt", "pc", "px", "Q", "deg", "grad", "rad", "turn", "s", "ms", "Hz", "kHz", "dpi", "dpcm", "dppx", "fr"];
            function suffix(unit) { return unit === "number" ? "" : unit === "percent" ? "%" : unit; }

            class CSSStyleValue {
                constructor(text) { Object.defineProperty(this, "_text", { value: String(text), writable: true }); }
                toString() { return this._text; }
                static parse(property, text) { return parseValue(String(text)); }
                static parseAll(property, text) { return [parseValue(String(text))]; }
            }
            class CSSKeywordValue extends CSSStyleValue {
                constructor(value) { super(value); this.value = String(value); }
            }
            class CSSUnitValue extends CSSStyleValue {
                constructor(value, unit) {
                    super(String(value) + suffix(unit));
                    this.value = Number(value);
                    this.unit = String(unit);
                }
            }
            class CSSNumericValue extends CSSStyleValue { }
            function parseValue(text) {
                text = text.trim();
                var match = /^(-?(?:\d+\.?\d*|\.\d+)(?:e[+-]?\d+)?)(%|[a-zA-Z]*)$/.exec(text);
                if (match) {
                    var unit = match[2] === "" ? "number" : match[2] === "%" ? "percent" : match[2];
                    if (unit === "number" || units.indexOf(unit) >= 0) return new CSSUnitValue(Number(match[1]), unit);
                }
                if (/^[a-zA-Z-]+$/.test(text) && !/^(?:rgb|hsl)/.test(text)) return new CSSKeywordValue(text);
                return new CSSStyleValue(text);
            }

            function text(value) { return value === undefined || value === null ? "" : String(value); }

            class StylePropertyMap {
                constructor(owner) { Object.defineProperty(this, "_owner", { value: owner }); }
                get size() { return this._owner.style.length; }
                get(property) {
                    var value = this._owner.style.getPropertyValue(property);
                    return value === "" ? undefined : parseValue(value);
                }
                getAll(property) { var value = this.get(property); return value === undefined ? [] : [value]; }
                has(property) { return this._owner.style.getPropertyValue(property) !== ""; }
                set(property) {
                    var values = Array.prototype.slice.call(arguments, 1).map(text);
                    this._owner.style.setProperty(property, values.join(" "));
                }
                append(property) {
                    var values = Array.prototype.slice.call(arguments, 1).map(text);
                    var existing = this._owner.style.getPropertyValue(property);
                    this._owner.style.setProperty(property, (existing === "" ? "" : existing + " ") + values.join(" "));
                }
                delete(property) { this._owner.style.removeProperty(property); }
                clear() { this._owner.style.cssText = ""; }
                forEach(callback, thisArg) {
                    var self = this;
                    this.entries().forEach(function (entry) { callback.call(thisArg, entry[1], entry[0], self); });
                }
                entries() {
                    var style = this._owner.style, list = [];
                    for (var i = 0; i < style.length; i++) {
                        var name = style.item(i);
                        list.push([name, [parseValue(style.getPropertyValue(name))]]);
                    }
                    return list;
                }
                keys() { return this.entries().map(function (e) { return e[0]; }); }
                values() { return this.entries().map(function (e) { return e[1]; }); }
                [Symbol.iterator]() { return this.entries()[Symbol.iterator](); }
            }

            var maps = new WeakMap();
            function mapOf(element) {
                var map = maps.get(element);
                if (!map) { map = new StylePropertyMap(element); maps.set(element, map); }
                return map;
            }

            var factories = {};
            units.forEach(function (unit) { factories[unit] = function (value) { return new CSSUnitValue(value, unit); }; });
            return { CSSStyleValue: CSSStyleValue, CSSKeywordValue: CSSKeywordValue, CSSUnitValue: CSSUnitValue, CSSNumericValue: CSSNumericValue, StylePropertyMap: StylePropertyMap, mapOf: mapOf, factories: factories, units: units };
        })()
        """;
}
