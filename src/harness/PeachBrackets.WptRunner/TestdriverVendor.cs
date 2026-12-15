namespace PeachBrackets.WptRunner;

/// <summary>
/// What the page's <c>testdriver-vendor.js</c> is: the part of testdriver.js a browser's automation fills in. Here the actions are done in the page, by
/// dispatching the events a user's input would raise, so tests that drive a control with a click or keys run instead of failing on "not implemented".
/// The pointer and keyboard model is the minimum those tests need: no hit testing, no default actions beyond a text control's value.
/// </summary>
internal static class TestdriverVendor
{
    public const string Script = """
        (function () {
            var internal = window.test_driver_internal;
            if (!internal) return;
            internal.in_automation = true;

            function make(type, init) {
                var options = Object.assign({ bubbles: true, cancelable: true }, init || {});
                var name = /^key/.test(type) ? 'KeyboardEvent' : /^(mouse|click|dblclick|contextmenu)/.test(type) ? 'MouseEvent' : /^pointer/.test(type) ? 'PointerEvent' : 'Event';
                var Constructor = typeof window[name] === 'function' ? window[name] : Event;
                var event = new Constructor(type, options);
                for (var key in options) { if (!(key in event)) { try { event[key] = options[key]; } catch (e) {} } }
                return event;
            }
            function fire(target, type, init) { return target.dispatchEvent(make(type, init)); }
            function target(element) { return element || document.activeElement || document.body; }

            // The WebDriver code points of the keys a test sends, with the key and key code a browser reports for each.
            var NAMED = { '': ['Enter', 13], '': ['Enter', 13], '': ['Tab', 9], '': ['Escape', 27], '': ['Backspace', 8], '': [' ', 32],
                          '': ['ArrowLeft', 37], '': ['ArrowUp', 38], '': ['ArrowRight', 39], '': ['ArrowDown', 40] };

            // Tab: what a browser does with it, the focus moving to the next stop of the sequential order (positive tabindex first, then document order).
            function moveFocus(from, backwards) {
                var all = Array.prototype.slice.call(document.querySelectorAll('*')).filter(function (e) {
                    var t = e.getAttribute('tabindex');
                    return typeof window.__peachFocusable === 'function' && window.__peachFocusable(e) && !(t !== null && parseInt(t, 10) < 0);
                });
                var index = function (e) { var t = parseInt(e.getAttribute('tabindex'), 10); return t > 0 ? t : 0; };
                var ordered = all.filter(function (e) { return index(e) > 0; }).sort(function (a, b) { return index(a) - index(b) || (a.compareDocumentPosition(b) & 4 ? -1 : 1); })
                    .concat(all.filter(function (e) { return index(e) === 0; }));
                if (!ordered.length) return;
                var at = ordered.indexOf(document.activeElement && document.activeElement !== document.body ? document.activeElement : from);
                var next = at < 0 ? (backwards ? ordered.length - 1 : 0) : at + (backwards ? -1 : 1);
                if (next >= 0 && next < ordered.length) ordered[next].focus();
            }

            function type(element, key) {
                var el = target(element);
                var named = NAMED[key];
                var name = named ? named[0] : key;
                var code = named ? (named[0] === ' ' ? 'Space' : named[0]) : key.length === 1 ? 'Key' + key.toUpperCase() : key;
                var keyCode = named ? named[1] : key.length === 1 ? key.toUpperCase().charCodeAt(0) : 0;
                var init = { key: name, code: code, keyCode: keyCode, which: keyCode };
                var proceed = fire(el, 'keydown', init);
                if (proceed && name === 'Enter' && el.localName === 'a' && el.hasAttribute('href')) el.click();
                if (proceed && name === 'Tab') moveFocus(el, false);
                if (name.length === 1 && fire(el, 'keypress', init) && 'value' in el && !el.readOnly && !el.disabled) {
                    el.value = (el.value || '') + name;
                    fire(el, 'input', { data: name, inputType: 'insertText' });
                }
                fire(el, 'keyup', init);
            }

            internal.click = function (element) {
                var coords = { clientX: 0, clientY: 0, button: 0 };
                fire(element, 'pointerdown', coords); fire(element, 'mousedown', coords);
                fire(element, 'pointerup', coords); fire(element, 'mouseup', coords);
                // A click on a link is followed by the engine itself; what is left here is the frame a target names.
                if (fire(element, 'click', coords)) {
                    for (var link = element; link && link.nodeType === 1; link = link.parentNode) {
                        if (link.localName === 'a' && link.hasAttribute('href')) {
                            var href = link.getAttribute('href');
                            // A link whose target names a frame navigates that frame (an empty target falls back to the <base>'s).
                            var base = document.querySelector('base[target]');
                            var targetName = link.getAttribute('target') || (base && base.getAttribute('target')) || '';
                            if (targetName && !/^_(self|blank|top|parent)$/i.test(targetName) && !/^\s*javascript:/i.test(href)) {
                                var frame = document.querySelector('iframe[name="' + targetName + '"]');
                                if (frame) frame.src = new URL(href, document.baseURI).href;
                            }
                            break;
                        }
                    }
                }
                return Promise.resolve();
            };
            var keyRequests = 0;
            internal.send_keys = function (element, keys) {
                // A test that presses a key until something the engine does not do happens (a text field scrolling to its caret) would press it until the script ran
                // out of memory, so no page gets more than a thousand requests.
                if (++keyRequests > 1000) return Promise.reject(new Error('send_keys: more than 1000 requests in one page'));
                for (var i = 0; i < keys.length; i++) type(element, keys[i]);
                return Promise.resolve();
            };
            internal.action_sequence = function (sources) {
                (sources || []).forEach(function (source) {
                    var el = null;
                    (source.actions || []).forEach(function (action) {
                        if (source.type === 'pointer') {
                            if (action.type === 'pointerMove' && action.origin && action.origin.nodeType) el = action.origin;
                            var init = { clientX: action.x || 0, clientY: action.y || 0, button: action.button || 0 };
                            if (action.type === 'pointerDown') { fire(target(el), 'pointerdown', init); fire(target(el), 'mousedown', init); }
                            else if (action.type === 'pointerUp') { fire(target(el), 'pointerup', init); fire(target(el), 'mouseup', init); fire(target(el), 'click', init); }
                            else if (action.type === 'pointerMove') { fire(target(el), 'pointermove', init); fire(target(el), 'mousemove', init); }
                        } else if (source.type === 'key') {
                            if (action.type === 'keyDown') type(null, action.value);
                        }
                    });
                });
                return Promise.resolve();
            };
            internal.bless = function (intent, action) { return Promise.resolve(action ? action() : undefined); };
            internal.set_test_context = function () {};
            internal.minimize_window = function () { return Promise.resolve(); };
            internal.set_window_rect = function () { return Promise.resolve(); };
            internal.delete_all_cookies = function () { return Promise.resolve(); };
            internal.freeze = function () { return Promise.resolve(); };
        })();
        """;
}
