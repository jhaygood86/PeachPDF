namespace PeachBrackets.Scripting.Internal;

/// <summary>The parts of the page's global environment that are plainest as script: they use only what the node and event objects already expose.</summary>
internal static class ExtrasScripts
{
    /// <summary>
    /// <c>navigator.registerProtocolHandler</c> and <c>unregisterProtocolHandler</c>: the checks of the HTML standard (the scheme is a safelisted one or
    /// <c>web+</c> and ASCII letters, the URL contains <c>%s</c>, parses, and is of this origin); no handler is kept, as there is no browser to use one.
    /// </summary>
    public const string NavigatorHandlers = """
        (function (navigator, global) {
            var safelisted = ["bitcoin", "ftp", "ftps", "geo", "im", "irc", "ircs", "magnet", "mailto", "matrix", "mms", "news", "nntp", "openpgp4fpr", "sftp", "sip", "sms", "smsto", "ssh", "tel", "urn", "webcal", "wtai", "xmpp"];
            function check(scheme, url) {
                var lower = scheme.replace(/[A-Z]/g, function (c) { return c.toLowerCase(); });
                if (safelisted.indexOf(lower) < 0 && !/^web\+[a-z]+$/.test(lower)) throw new DOMException("The scheme '" + scheme + "' cannot be registered.", "SecurityError");
                if (url.indexOf("%s") < 0) throw new DOMException("The URL does not contain '%s'.", "SyntaxError");
                var parsed;
                try { parsed = new URL(url, global.document.baseURI); } catch (e) { throw new DOMException("The URL is not valid.", "SyntaxError"); }
                if ((parsed.protocol !== "http:" && parsed.protocol !== "https:") || parsed.origin !== global.location.origin)
                    throw new DOMException("The URL must be of the same origin as the document.", "SecurityError");
            }
            function arity(name, count, given) {
                if (given < count) throw new TypeError("Failed to execute '" + name + "' on 'Navigator': " + count + " arguments required, but only " + given + " present.");
            }
            Object.defineProperty(navigator, "registerProtocolHandler", { enumerable: true, configurable: true, writable: true, value: function registerProtocolHandler(scheme, url) {
                arity("registerProtocolHandler", 2, arguments.length);
                check(String(scheme), String(url));
            } });
            Object.defineProperty(navigator, "unregisterProtocolHandler", { enumerable: true, configurable: true, writable: true, value: function unregisterProtocolHandler(scheme, url) {
                arity("unregisterProtocolHandler", 2, arguments.length);
                check(String(scheme), String(url));
            } });
        })(globalThis.navigator, globalThis)
        """;

    /// <summary>The <c>DOMException</c> interface: an Error with a name, a message and the legacy numeric code of its name.</summary>
    public const string DomException = """
        (function () {
            var codes = {
                IndexSizeError: 1, HierarchyRequestError: 3, WrongDocumentError: 4, InvalidCharacterError: 5, NoModificationAllowedError: 7,
                NotFoundError: 8, NotSupportedError: 9, InUseAttributeError: 10, InvalidStateError: 11, SyntaxError: 12, InvalidModificationError: 13,
                NamespaceError: 14, InvalidAccessError: 15, TypeMismatchError: 17, SecurityError: 18, NetworkError: 19, AbortError: 20,
                URLMismatchError: 21, QuotaExceededError: 22, TimeoutError: 23, InvalidNodeTypeError: 24, DataCloneError: 25
            };
            var constants = {
                INDEX_SIZE_ERR: 1, DOMSTRING_SIZE_ERR: 2, HIERARCHY_REQUEST_ERR: 3, WRONG_DOCUMENT_ERR: 4, INVALID_CHARACTER_ERR: 5,
                NO_DATA_ALLOWED_ERR: 6, NO_MODIFICATION_ALLOWED_ERR: 7, NOT_FOUND_ERR: 8, NOT_SUPPORTED_ERR: 9, INUSE_ATTRIBUTE_ERR: 10,
                INVALID_STATE_ERR: 11, SYNTAX_ERR: 12, INVALID_MODIFICATION_ERR: 13, NAMESPACE_ERR: 14, INVALID_ACCESS_ERR: 15,
                VALIDATION_ERR: 16, TYPE_MISMATCH_ERR: 17, SECURITY_ERR: 18, NETWORK_ERR: 19, ABORT_ERR: 20, URL_MISMATCH_ERR: 21,
                QUOTA_EXCEEDED_ERR: 22, TIMEOUT_ERR: 23, INVALID_NODE_TYPE_ERR: 24, DATA_CLONE_ERR: 25
            };
            var store = new WeakMap();
            function DOMException(message, name) {
                if (new.target === undefined)
                    throw new TypeError("Failed to construct 'DOMException': Please use the 'new' operator, this DOM object constructor cannot be called as a function.");
                store.set(this, { message: message === undefined ? "" : String(message), name: name === undefined ? "Error" : String(name) });
            }
            DOMException.prototype = Object.create(Error.prototype);
            Object.defineProperty(DOMException.prototype, "constructor", { value: DOMException, writable: true, configurable: true });
            function state(self) {
                var s = store.get(self);
                if (!s) throw new TypeError("Illegal invocation");
                return s;
            }
            Object.defineProperty(DOMException.prototype, "name", { get: function () { return state(this).name; }, enumerable: true, configurable: true });
            Object.defineProperty(DOMException.prototype, "message", { get: function () { return state(this).message; }, enumerable: true, configurable: true });
            Object.defineProperty(DOMException.prototype, "code", { get: function () { return codes[state(this).name] || 0; }, enumerable: true, configurable: true });
            Object.defineProperty(DOMException.prototype, Symbol.toStringTag, { value: "DOMException", configurable: true });
            // Error.prototype.toString would read name and message through the prototype, where they have no state; this reads the exception's own.
            Object.defineProperty(DOMException.prototype, "toString", {
                value: function toString() { var s = state(this); return s.message ? s.name + ": " + s.message : s.name; },
                writable: true, configurable: true
            });
            for (var key in constants) {
                Object.defineProperty(DOMException, key, { value: constants[key], enumerable: true });
                Object.defineProperty(DOMException.prototype, key, { value: constants[key], enumerable: true });
            }
            return DOMException;
        })()
        """;

    /// <summary>AbortController and AbortSignal, NodeFilter, TreeWalker and NodeIterator.</summary>
    public const string Interfaces = """
        (function (global) {
            function define(name, value) {
                Object.defineProperty(global, name, { value: value, writable: true, configurable: true });
            }
            function tag(constructor, name) {
                Object.defineProperty(constructor.prototype, Symbol.toStringTag, { value: name, configurable: true });
            }

            // ---- AbortSignal and AbortController
            var TOKEN = {};
            var abortFns = new WeakMap();
            class AbortSignal extends EventTarget {
                #aborted = false;
                #reason = undefined;
                constructor(token) {
                    if (token !== TOKEN) throw new TypeError("Illegal constructor");
                    super();
                    abortFns.set(this, (reason) => {
                        if (this.#aborted) return;
                        this.#aborted = true;
                        this.#reason = reason;
                        this.dispatchEvent(new Event("abort"));
                    });
                }
                get aborted() { return this.#aborted; }
                get reason() { return this.#reason; }
                throwIfAborted() { if (this.#aborted) throw this.#reason; }
                static abort(reason) {
                    var signal = new AbortSignal(TOKEN);
                    abortFns.get(signal)(reason === undefined ? new DOMException("signal is aborted without reason", "AbortError") : reason);
                    return signal;
                }
                static timeout(milliseconds) {
                    var signal = new AbortSignal(TOKEN);
                    setTimeout(function () { abortFns.get(signal)(new DOMException("signal timed out", "TimeoutError")); }, milliseconds);
                    return signal;
                }
                static any(signals) {
                    var result = new AbortSignal(TOKEN);
                    for (var source of signals) {
                        if (source.aborted) { abortFns.get(result)(source.reason); return result; }
                    }
                    for (var source of signals) {
                        (function (s) { s.addEventListener("abort", function () { abortFns.get(result)(s.reason); }); })(source);
                    }
                    return result;
                }
            }
            tag(AbortSignal, "AbortSignal");
            class AbortController {
                #signal = new AbortSignal(TOKEN);
                get signal() { return this.#signal; }
                abort(reason) {
                    abortFns.get(this.#signal)(reason === undefined ? new DOMException("signal is aborted without reason", "AbortError") : reason);
                }
            }
            tag(AbortController, "AbortController");
            define("AbortSignal", AbortSignal);
            define("AbortController", AbortController);

            // ---- NodeFilter
            var NodeFilter = {
                FILTER_ACCEPT: 1, FILTER_REJECT: 2, FILTER_SKIP: 3,
                SHOW_ALL: 0xFFFFFFFF, SHOW_ELEMENT: 0x1, SHOW_ATTRIBUTE: 0x2, SHOW_TEXT: 0x4, SHOW_CDATA_SECTION: 0x8, SHOW_ENTITY_REFERENCE: 0x10,
                SHOW_ENTITY: 0x20, SHOW_PROCESSING_INSTRUCTION: 0x40, SHOW_COMMENT: 0x80, SHOW_DOCUMENT: 0x100, SHOW_DOCUMENT_TYPE: 0x200,
                SHOW_DOCUMENT_FRAGMENT: 0x400, SHOW_NOTATION: 0x800
            };
            Object.defineProperty(NodeFilter, Symbol.toStringTag, { value: "NodeFilter", configurable: true });
            define("NodeFilter", NodeFilter);

            // ---- TreeWalker and NodeIterator: faces over the DOM's own objects (the walk is in the DOM; this keeps what a page reads back, the filter it gave).
            var traversal = global.__traversal;
            delete global.__traversal;
            var states = new WeakMap();

            function make(Type, root, whatToShow, filter, native) {
                if (!root || typeof root.nodeType !== "number")
                    throw new TypeError("The root is not a Node.");
                var object = Object.create(Type.prototype);
                var bits = whatToShow === undefined ? 0xFFFFFFFF : whatToShow >>> 0;
                var kept = filter === undefined ? null : filter;
                states.set(object, { root: root, whatToShow: bits, filter: kept, handle: native(root, bits, kept) });
                return object;
            }
            function stateOf(object) {
                var state = states.get(object);
                if (!state) throw new TypeError("Illegal invocation");
                return state;
            }
            function readonly(Type, name, get) {
                Object.defineProperty(Type.prototype, name, { get: function () { return get(stateOf(this)); }, enumerable: true, configurable: true });
            }
            function method(Type, name, length, body) {
                Object.defineProperty(Type.prototype, name, {
                    value: { [name]: function () { return body(stateOf(this)); } }[name], writable: true, configurable: true, enumerable: true
                });
            }

            function TreeWalker() { throw new TypeError("Illegal constructor"); }
            readonly(TreeWalker, "root", function (s) { return s.root; });
            readonly(TreeWalker, "whatToShow", function (s) { return s.whatToShow; });
            readonly(TreeWalker, "filter", function (s) { return s.filter; });
            Object.defineProperty(TreeWalker.prototype, "currentNode", {
                get: function () { return traversal.current(stateOf(this).handle); },
                set: function (value) {
                    if (!value || typeof value.nodeType !== "number") throw new TypeError("The value is not a Node.");
                    traversal.setCurrent(stateOf(this).handle, value);
                },
                enumerable: true, configurable: true
            });
            ["parentNode", "firstChild", "lastChild", "previousSibling", "nextSibling", "previousNode", "nextNode"].forEach(function (name) {
                method(TreeWalker, name, 0, function (s) { return traversal.step(s.handle, name); });
            });
            tag(TreeWalker, "TreeWalker");

            function NodeIterator() { throw new TypeError("Illegal constructor"); }
            readonly(NodeIterator, "root", function (s) { return s.root; });
            readonly(NodeIterator, "whatToShow", function (s) { return s.whatToShow; });
            readonly(NodeIterator, "filter", function (s) { return s.filter; });
            readonly(NodeIterator, "referenceNode", function (s) { return traversal.current(s.handle); });
            readonly(NodeIterator, "pointerBeforeReferenceNode", function (s) { return traversal.before(s.handle); });
            method(NodeIterator, "nextNode", 0, function (s) { return traversal.step(s.handle, "nextNode"); });
            method(NodeIterator, "previousNode", 0, function (s) { return traversal.step(s.handle, "previousNode"); });
            method(NodeIterator, "detach", 0, function () { });
            tag(NodeIterator, "NodeIterator");
            define("TreeWalker", TreeWalker);
            define("NodeIterator", NodeIterator);

            var documentPrototype = Object.getPrototypeOf(global.document);
            Object.defineProperty(documentPrototype, "createTreeWalker", {
                value: function createTreeWalker(root, whatToShow, filter) {
                    if (arguments.length === 0) throw new TypeError("1 argument required, but only 0 present.");
                    return make(TreeWalker, root, whatToShow, filter, traversal.walker);
                },
                writable: true, configurable: true, enumerable: true
            });
            Object.defineProperty(documentPrototype, "createNodeIterator", {
                value: function createNodeIterator(root, whatToShow, filter) {
                    if (arguments.length === 0) throw new TypeError("1 argument required, but only 0 present.");
                    return make(NodeIterator, root, whatToShow, filter, traversal.iterator);
                },
                writable: true, configurable: true, enumerable: true
            });
        })(globalThis);
        """;
}
