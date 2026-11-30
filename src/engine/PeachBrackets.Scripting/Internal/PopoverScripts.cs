namespace PeachBrackets.Scripting.Internal;

/// <summary>Script helpers that stay in script: <c>element.dataset</c>. The Popover API itself is the DOM's own.</summary>
internal static class PopoverScripts
{
    /// <summary><c>element.dataset</c> as a live view of the element's <c>data-*</c> attributes: reading, writing, deleting and listing go to the attributes.</summary>
    public const string Dataset = """
        (function (global) {
            "use strict";
            var proto = global.HTMLElement.prototype;
            var views = new WeakMap();
            function attribute(key) { return "data-" + key.replace(/[A-Z]/g, function (c) { return "-" + c.toLowerCase(); }); }
            function camel(name) { return name.slice(5).replace(/-([a-z])/g, function (m, c) { return c.toUpperCase(); }); }
            function keys(element) {
                var list = [];
                for (var i = 0; i < element.attributes.length; i++) {
                    var name = element.attributes[i].name;
                    if (name.indexOf("data-") === 0 && !/[A-Z]/.test(name)) list.push(camel(name));
                }
                return list;
            }
            Object.defineProperty(proto, "dataset", { get: function () {
                var element = this, view = views.get(element);
                if (view) return view;
                view = new Proxy({}, {
                    get: function (t, k) { if (typeof k !== "string") return undefined; var v = element.getAttribute(attribute(k)); return v === null ? undefined : v; },
                    set: function (t, k, v) { if (typeof k === "string") element.setAttribute(attribute(k), String(v)); return true; },
                    has: function (t, k) { return typeof k === "string" && element.hasAttribute(attribute(k)); },
                    deleteProperty: function (t, k) { if (typeof k === "string") element.removeAttribute(attribute(k)); return true; },
                    ownKeys: function () { return keys(element); },
                    getOwnPropertyDescriptor: function (t, k) {
                        if (typeof k !== "string" || !element.hasAttribute(attribute(k))) return undefined;
                        return { value: element.getAttribute(attribute(k)), writable: true, enumerable: true, configurable: true };
                    },
                    defineProperty: function (t, k, d) { if (typeof k === "string" && "value" in d) element.setAttribute(attribute(k), String(d.value)); return true; }
                });
                views.set(element, view);
                return view;
            }, enumerable: true, configurable: true });
        })
        """;
}
