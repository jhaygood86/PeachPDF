namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// <c>IntersectionObserver</c> and <c>ResizeObserver</c>, in script. The document has no event for a layout that changed, so a target is looked at when it is observed and
/// then on a timer of the page's own clock that waits longer each time nothing changed; a callback that is delivered is delivered from that timer, as a task. What an
/// observer reports is read from the layout the way a script's own <c>getBoundingClientRect</c> reads it. Not modelled: the clipping of a target by the scroll
/// containers between it and the root (only the root's own box and its margin clip it), and an observer of another document's targets.
/// </summary>
internal static class LayoutObserverScripts
{
    public const string Source = """
        (function (global) {
            "use strict";
            var TOKEN = {};
            function define(name, value) { Object.defineProperty(global, name, { value: value, writable: true, configurable: true }); }
            function tag(constructor, name) { Object.defineProperty(constructor.prototype, Symbol.toStringTag, { value: name, configurable: true }); }
            function readonly(proto, name, get) { Object.defineProperty(proto, name, { get: get, enumerable: true, configurable: true }); }
            function isElement(x) { return x !== null && typeof x === "object" && x.nodeType === 1; }

            var observers = [];
            var timer = 0;
            var wait = 100;
            function active() { for (var i = 0; i < observers.length; i++) if (observers[i]._targets.length) return true; return false; }
            function schedule(ms) {
                if (timer || !active()) return;
                timer = global.setTimeout(function () {
                    timer = 0;
                    var changed = false;
                    var list = observers.slice();
                    for (var i = 0; i < list.length; i++) if (list[i]._look()) changed = true;
                    wait = changed ? 100 : Math.min(wait * 2, 2000);
                    schedule(wait);
                }, ms);
            }
            function join(observer) { if (observers.indexOf(observer) < 0) observers.push(observer); wait = 100; if (timer) { global.clearTimeout(timer); timer = 0; } schedule(0); }
            function leave(observer) { if (!observer._targets.length) { var at = observers.indexOf(observer); if (at >= 0) observers.splice(at, 1); } }

            function rectOf(x, y, w, h) { return new DOMRectReadOnly(x, y, w, h); }

            // ---------------------------------------------------------------- IntersectionObserver
            var state = new WeakMap();
            function IntersectionObserverEntry(token, init) {
                if (token !== TOKEN) throw new TypeError("Illegal constructor");
                state.set(this, init);
            }
            ["time", "rootBounds", "boundingClientRect", "intersectionRect", "isIntersecting", "isVisible", "intersectionRatio", "target"].forEach(function (name) {
                readonly(IntersectionObserverEntry.prototype, name, function () { return state.get(this)[name]; });
            });
            tag(IntersectionObserverEntry, "IntersectionObserverEntry");

            function parseMargin(text, what) {
                var parts = String(text === undefined ? "0px" : text).trim().split(/\s+/);
                if (parts.length === 1 && parts[0] === "") parts = ["0px"];
                if (parts.length > 4) throw new SyntaxError("Failed to construct 'IntersectionObserver': Extra text found at the end of " + what + ".");
                var values = parts.map(function (part) {
                    var m = /^(-?\d*\.?\d+)(px|%)$/.exec(part);
                    if (!m) throw new SyntaxError("Failed to construct 'IntersectionObserver': " + what + " must be specified in pixels or percent.");
                    return { value: parseFloat(m[1]), percent: m[2] === "%" };
                });
                if (values.length === 1) values = [values[0], values[0], values[0], values[0]];
                else if (values.length === 2) values = [values[0], values[1], values[0], values[1]];
                else if (values.length === 3) values = [values[0], values[1], values[2], values[1]];
                return values;
            }
            function IntersectionObserver(callback, options) {
                if (new.target === undefined) throw new TypeError("Failed to construct 'IntersectionObserver': Please use the 'new' operator, this DOM object constructor cannot be called as a function.");
                if (typeof callback !== "function") throw new TypeError("Failed to construct 'IntersectionObserver': The callback provided as parameter 1 is not a function.");
                options = options === undefined || options === null ? {} : options;
                var root = options.root === undefined ? null : options.root;
                if (root !== null && !isElement(root) && !(root && root.nodeType === 9)) throw new TypeError("Failed to construct 'IntersectionObserver': Failed to read the 'root' property from 'IntersectionObserverInit': The provided value is not of type '(Document or Element)'.");
                var margin = parseMargin(options.rootMargin, "rootMargin");
                var thresholds = options.threshold === undefined ? [0] : Array.isArray(options.threshold) ? options.threshold.slice() : [options.threshold];
                if (!thresholds.length) thresholds = [0];
                thresholds = thresholds.map(function (t) {
                    t = Number(t);
                    if (!(t >= 0 && t <= 1)) throw new RangeError("Failed to construct 'IntersectionObserver': Threshold values must be numbers between 0 and 1.");
                    return t;
                }).sort(function (a, b) { return a - b; });
                var self = Reflect.construct(Object, [], new.target);
                state.set(self, { callback: callback, root: root, margin: margin, rootMarginText: margin.map(function (m) { return m.value + (m.percent ? "%" : "px"); }).join(" "), thresholds: thresholds, queue: [] });
                Object.defineProperty(self, "_targets", { value: [], enumerable: false, writable: true });
                return self;
            }
            IntersectionObserver.prototype = Object.create(Object.prototype, { constructor: { value: IntersectionObserver, writable: true, configurable: true } });
            readonly(IntersectionObserver.prototype, "root", function () { return state.get(this).root; });
            readonly(IntersectionObserver.prototype, "rootMargin", function () { return state.get(this).rootMarginText; });
            readonly(IntersectionObserver.prototype, "thresholds", function () { return Object.freeze(state.get(this).thresholds.slice()); });
            function rootBoxOf(self) {
                var s = state.get(self), r;
                if (s.root && s.root.nodeType === 1) { var b = s.root.getBoundingClientRect(); r = { left: b.left, top: b.top, right: b.right, bottom: b.bottom }; }
                else r = { left: 0, top: 0, right: global.innerWidth, bottom: global.innerHeight };
                var w = r.right - r.left, h = r.bottom - r.top;
                var m = s.margin;
                r.top -= m[0].percent ? h * m[0].value / 100 : m[0].value;
                r.right += m[1].percent ? w * m[1].value / 100 : m[1].value;
                r.bottom += m[2].percent ? h * m[2].value / 100 : m[2].value;
                r.left -= m[3].percent ? w * m[3].value / 100 : m[3].value;
                return r;
            }
            IntersectionObserver.prototype.observe = function (target) {
                if (!isElement(target)) throw new TypeError("Failed to execute 'observe' on 'IntersectionObserver': parameter 1 is not of type 'Element'.");
                for (var i = 0; i < this._targets.length; i++) if (this._targets[i].element === target) return;
                this._targets.push({ element: target, index: -1, intersecting: false });
                join(this);
            };
            IntersectionObserver.prototype.unobserve = function (target) {
                this._targets = this._targets.filter(function (t) { return t.element !== target; });
                leave(this);
            };
            IntersectionObserver.prototype.disconnect = function () {
                this._targets = [];
                leave(this);
            };
            IntersectionObserver.prototype.takeRecords = function () { var s = state.get(this); var q = s.queue; s.queue = []; return q; };
            Object.defineProperty(IntersectionObserver.prototype, "_look", {
                value: function () {
                    var s = state.get(this), changed = false, root = rootBoxOf(this), now = global.performance.now();
                    for (var i = 0; i < this._targets.length; i++) {
                        var t = this._targets[i], el = t.element, box = el.getBoundingClientRect();
                        var shown = el.isConnected && (box.width > 0 || box.height > 0 || el.getClientRects().length > 0);
                        var left = Math.max(box.left, root.left), top = Math.max(box.top, root.top), right = Math.min(box.right, root.right), bottom = Math.min(box.bottom, root.bottom);
                        var touches = shown && left <= right && top <= bottom;
                        var area = box.width * box.height;
                        var ratio = !touches ? 0 : area > 0 ? Math.min(1, Math.max(0, (right - left) * (bottom - top) / area)) : 1;
                        var index = s.thresholds.length;
                        for (var k = 0; k < s.thresholds.length; k++) if (s.thresholds[k] > ratio) { index = k; break; }
                        if (index !== t.index || touches !== t.intersecting) {
                            t.index = index; t.intersecting = touches; changed = true;
                            s.queue.push(new IntersectionObserverEntry(TOKEN, {
                                time: now, target: el, isIntersecting: touches, isVisible: false, intersectionRatio: ratio,
                                rootBounds: rectOf(root.left, root.top, root.right - root.left, root.bottom - root.top),
                                boundingClientRect: rectOf(box.left, box.top, box.width, box.height),
                                intersectionRect: touches ? rectOf(left, top, right - left, bottom - top) : rectOf(0, 0, 0, 0)
                            }));
                        }
                    }
                    if (s.queue.length) {
                        var entries = s.queue; s.queue = [];
                        try { s.callback.call(this, entries, this); } catch (e) { global.reportError(e); }
                    }
                    return changed;
                },
                enumerable: false
            });
            tag(IntersectionObserver, "IntersectionObserver");

            // ---------------------------------------------------------------- ResizeObserver
            var sizes = new WeakMap();
            function ResizeObserverSize(token, inline, block) {
                if (token !== TOKEN) throw new TypeError("Illegal constructor");
                sizes.set(this, { inlineSize: inline, blockSize: block });
            }
            readonly(ResizeObserverSize.prototype, "inlineSize", function () { return sizes.get(this).inlineSize; });
            readonly(ResizeObserverSize.prototype, "blockSize", function () { return sizes.get(this).blockSize; });
            tag(ResizeObserverSize, "ResizeObserverSize");
            function ResizeObserverEntry(token, init) {
                if (token !== TOKEN) throw new TypeError("Illegal constructor");
                state.set(this, init);
            }
            ["target", "contentRect", "borderBoxSize", "contentBoxSize", "devicePixelContentBoxSize"].forEach(function (name) {
                readonly(ResizeObserverEntry.prototype, name, function () { return state.get(this)[name]; });
            });
            tag(ResizeObserverEntry, "ResizeObserverEntry");

            function ResizeObserver(callback) {
                if (new.target === undefined) throw new TypeError("Failed to construct 'ResizeObserver': Please use the 'new' operator, this DOM object constructor cannot be called as a function.");
                if (typeof callback !== "function") throw new TypeError("Failed to construct 'ResizeObserver': The callback provided as parameter 1 is not a function.");
                var self = Reflect.construct(Object, [], new.target);
                state.set(self, { callback: callback });
                Object.defineProperty(self, "_targets", { value: [], enumerable: false, writable: true });
                return self;
            }
            ResizeObserver.prototype = Object.create(Object.prototype, { constructor: { value: ResizeObserver, writable: true, configurable: true } });
            ResizeObserver.prototype.observe = function (target, options) {
                if (!isElement(target)) throw new TypeError("Failed to execute 'observe' on 'ResizeObserver': parameter 1 is not of type 'Element'.");
                var box = options && options.box === "border-box" ? "border-box" : "content-box";
                for (var i = 0; i < this._targets.length; i++) if (this._targets[i].element === target) { this._targets[i].box = box; return; }
                this._targets.push({ element: target, box: box, width: 0, height: 0 });
                join(this);
            };
            ResizeObserver.prototype.unobserve = function (target) {
                this._targets = this._targets.filter(function (t) { return t.element !== target; });
                leave(this);
            };
            ResizeObserver.prototype.disconnect = function () {
                this._targets = [];
                leave(this);
            };
            function px(value) { var n = parseFloat(value); return isNaN(n) ? 0 : n; }
            Object.defineProperty(ResizeObserver.prototype, "_look", {
                value: function () {
                    var s = state.get(this), entries = [];
                    for (var i = 0; i < this._targets.length; i++) {
                        var t = this._targets[i], el = t.element;
                        if (!el.isConnected) continue;
                        var box = el.getBoundingClientRect(), cs = global.getComputedStyle(el);
                        var contentWidth = Math.max(0, box.width - px(cs.paddingLeft) - px(cs.paddingRight) - px(cs.borderLeftWidth) - px(cs.borderRightWidth));
                        var contentHeight = Math.max(0, box.height - px(cs.paddingTop) - px(cs.paddingBottom) - px(cs.borderTopWidth) - px(cs.borderBottomWidth));
                        var width = t.box === "border-box" ? box.width : contentWidth, height = t.box === "border-box" ? box.height : contentHeight;
                        if (width === t.width && height === t.height) continue;
                        t.width = width; t.height = height;
                        entries.push(new ResizeObserverEntry(TOKEN, {
                            target: el,
                            contentRect: rectOf(px(cs.paddingLeft), px(cs.paddingTop), contentWidth, contentHeight),
                            borderBoxSize: [new ResizeObserverSize(TOKEN, box.width, box.height)],
                            contentBoxSize: [new ResizeObserverSize(TOKEN, contentWidth, contentHeight)],
                            devicePixelContentBoxSize: [new ResizeObserverSize(TOKEN, contentWidth * global.devicePixelRatio, contentHeight * global.devicePixelRatio)]
                        }));
                    }
                    if (entries.length) { try { s.callback.call(this, entries, this); } catch (e) { global.reportError(e); } }
                    return entries.length > 0;
                },
                enumerable: false
            });
            tag(ResizeObserver, "ResizeObserver");

            define("IntersectionObserver", IntersectionObserver);
            define("IntersectionObserverEntry", IntersectionObserverEntry);
            define("ResizeObserver", ResizeObserver);
            define("ResizeObserverEntry", ResizeObserverEntry);
            define("ResizeObserverSize", ResizeObserverSize);
        })(globalThis);
        """;
}
