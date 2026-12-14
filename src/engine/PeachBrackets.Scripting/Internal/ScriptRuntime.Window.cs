using Microsoft.Extensions.Logging;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Text;
using PeachBrackets.ScriptHosting;

namespace PeachBrackets.Scripting.Internal;

internal sealed partial class ScriptRuntime
{
    // One frame of the virtual clock, as a browser paints at 60 Hz.
    private const double FrameMs = 1000d / 60d;

    private sealed record Timer(int Id, double Due, long Order, JsValue Callback, JsValue[] Args, double? Interval, bool IsFrame);

    private readonly List<Timer> _timers = [];
    private int _nextTimerId = 1;
    private long _order;
    private int _callbacks;

    /// <summary>The virtual clock, in milliseconds since the document started.</summary>
    public double NowMs { get; private set; }

    private int AddTimer(JsValue callback, double delay, JsValue[] args, bool repeat, bool frame)
    {
        if (!Js.IsCallable(callback))
            return 0;

        var id = _nextTimerId++;
        var wait = double.IsFinite(delay) ? Math.Max(delay, 0) : 0;
        _timers.Add(new Timer(id, frame ? NextFrameAfter(NowMs) : NowMs + Math.Max(wait, repeat ? 1 : 0), _order++, callback, args, repeat ? Math.Max(wait, 1) : null, frame));
        return id;
    }

    private static double NextFrameAfter(double now) => (Math.Floor(now / FrameMs) + 1) * FrameMs;

    private void ClearTimer(JsValue id)
    {
        if (id.IsNumber())
            _timers.RemoveAll(t => t.Id == (int)id.AsNumber());
    }

    private System.Diagnostics.Stopwatch? _wallClock;

    private long _clockReads;

    /// <summary>Plays the timers and animation frames in order of their time, until none is left or a limit is reached.</summary>
    private async ValueTask PlayTimersAsync()
    {
        var limit = _options.MaxVirtualTime.TotalMilliseconds;
        _wallClock ??= System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            if (_options.MaxWallTime > TimeSpan.Zero && _wallClock.Elapsed > _options.MaxWallTime)
                break;

            // Requests the scripts have sent are answered before the clock moves on: they take no virtual time, and are delivered as a zero-delay timer.
            await DeliverRequestsAsync();
            var workersMoved = DeliverPortMessages() | DeliverFrameMessages() | await PumpWorkersAsync(NowMs) | await PumpFramesAsync(NowMs);
            if (workersMoved)
                continue;

            // A worker's timer that is due before the page's next one comes first, the clock moving to it.
            var nextPage = _timers.Count > 0 && _callbacks < _options.MaxCallbacks ? _timers.Min(t => t.Due) : (double?)null;
            var nextWake = NextWorkerWake() is { } workerWake ? (NextFrameWake() is { } frameWake ? Math.Min(workerWake, frameWake) : workerWake) : NextFrameWake();
            if (nextWake is { } wake && wake <= limit && wake > NowMs && (nextPage is null || wake < nextPage))
            {
                NowMs = wake;
                if (await PumpWorkersAsync(NowMs) | await PumpFramesAsync(NowMs))
                    continue;
            }

            if (nextPage is null)
                break;

            // The earliest timer, found by one scan: a page can have thousands waiting, and sorting them for each callback is quadratic.
            var next = _timers[0];
            foreach (var candidate in _timers)
            {
                if (candidate.Due < next.Due || (candidate.Due == next.Due && candidate.Order < next.Order))
                    next = candidate;
            }

            if (next.Due > limit)
                break;

            NowMs = Math.Max(NowMs, next.Due);
            if (next.IsFrame)
            {
                // Every callback asked for before this frame starts runs in it, with the same timestamp.
                var frame = _timers.Where(t => t.IsFrame && t.Due <= NowMs).OrderBy(t => t.Order).ToList();
                foreach (var callback in frame)
                {
                    _timers.Remove(callback);
                    _callbacks++;
                    Call(callback.Callback, Engine.Global, Js.Num(NowMs));
                }
            }
            else
            {
                _timers.Remove(next);
                _callbacks++;
                if (next.Interval is { } interval)
                    _timers.Add(next with { Due = NowMs + interval, Order = _order++ });

                Call(next.Callback, Engine.Global, next.Args);
            }
        }
    }

    /// <summary>Says what the page was left waiting for when the scripts stopped, or null when nothing was; see <see cref="ScriptLogEvents.PendingWork"/>.</summary>
    private void ReportPendingWork()
    {
        var parts = new List<string>();
        var limit = _options.MaxVirtualTime.TotalMilliseconds;
        if (_timers.Count > 0)
        {
            var next = _timers.OrderBy(t => t.Due).ThenBy(t => t.Order).First();
            var names = _timers.OrderBy(t => t.Due).Take(3).Select(t => t.IsFrame ? "animation frame" : (t.Callback.IsObject() && t.Callback.AsObject().Get("name") is { } n && n.IsString() && n.AsString().Length > 0 ? n.AsString() : "anonymous")).ToList();
            var why = next.Due > limit ? $", past the {limit:0} ms virtual limit" : _callbacks >= _options.MaxCallbacks ? ", callback limit reached" : string.Empty;
            parts.Add($"{_timers.Count} timers waiting (next at {next.Due - NowMs:0} ms{why}: {string.Join(", ", names)})");
        }

        if (_pendingRequests.Count > 0)
            parts.Add($"{_pendingRequests.Count} requests unanswered ({string.Join(", ", _pendingRequests.Take(3).Select(r => r.Url.AbsoluteUri))})");
        if (_pendingImages.Count > 0)
            parts.Add($"{_pendingImages.Count} images not loaded");
        if (_pendingMedia.Count > 0)
            parts.Add($"{_pendingMedia.Count} media not opened");

        var recent = _recentEvents.Count == 0 ? "no events" : string.Join(", ", _recentEvents);
        var text = (parts.Count == 0 ? "nothing scheduled" : string.Join("; ", parts)) + "; last events: " + recent;
        WriteLog(parts.Count == 0 ? LogLevel.Debug : LogLevel.Information, ScriptLogEvents.PendingWork, text);
    }

    private WindowObject InstallWindow()
    {
        var global = Engine.Global;
        global.Prototype = EventTargetPrototype;
        var window = new WindowObject(Engine, EventTargetPrototype, Services.Window);
        _coreTargets.Add(Services.Window, window);
        Serve(Document);

        void Define(string name, JsValue value) => global.FastSetProperty(name, new PropertyDescriptor(value, PropertyFlag.Writable | PropertyFlag.Configurable));

        Define("window", global);
        Define("self", global);
        Define("top", global);
        Define("parent", global);
        Define("frames", global);
        Define("document", Wrap(Document));

        // Constructors a page checks instanceof against, and the Node constants.
        var constructors = new (string Name, ObjectInstance Prototype)[]
        {
            ("EventTarget", EventTargetPrototype), ("Node", NodePrototype), ("Element", ElementPrototype), ("HTMLElement", ElementPrototype),
            ("Text", TextPrototype), ("CDATASection", CDataPrototype), ("CharacterData", CharacterDataPrototype), ("Comment", CommentPrototype),
            ("ProcessingInstruction", ProcessingInstructionPrototype), ("DocumentType", DocumentTypePrototype), ("Document", DocumentPrototype), ("XMLDocument", XmlDocumentPrototype), ("HTMLDocument", DocumentPrototype),
            ("DocumentFragment", FragmentPrototype), ("ShadowRoot", ShadowRootPrototype), ("CSSStyleDeclaration", StylePrototype), ("DOMTokenList", TokenListPrototype),
        };

        foreach (var (name, prototype) in constructors)
        {
            var captured = name;
            var constructor = Js.Constructor(Engine, name, prototype, 0, (_, _, _) => throw TypeError($"Illegal constructor: {captured}"));
            if (name == "Node")
            {
                // The node-type constants are on the interface as well as on every node.
                foreach (var constant in new[] { "ELEMENT_NODE", "ATTRIBUTE_NODE", "TEXT_NODE", "CDATA_SECTION_NODE", "ENTITY_REFERENCE_NODE", "ENTITY_NODE", "PROCESSING_INSTRUCTION_NODE", "COMMENT_NODE", "DOCUMENT_NODE", "DOCUMENT_TYPE_NODE", "DOCUMENT_FRAGMENT_NODE", "NOTATION_NODE" })
                    constructor.FastSetProperty(constant, prototype.GetOwnProperty(constant));
            }

            Define(name, constructor);
        }

        // One interface per kind of element, so an instanceof check tells an iframe from a div as it does in a browser (React asks).
        foreach (var (tag, name) in ElementInterfaces)
        {
            var prototype = ElementPrototypeFor(tag);
            if (ReferenceEquals(prototype, ElementPrototype)) continue;
            var captured = name;
            Define(name, Js.Constructor(Engine, name, prototype, 0, (_, _, _) => throw TypeError($"Illegal constructor: {captured}")));
        }

        InstallExtras();
        InstallLazyWebGlobals();
        InstallTypedOmGlobals();

        if (FramesParent is not null && Services.DocumentAddress is null) Define("location", LocationObject());
        Define("navigator", NavigatorObject());
        Engine.Execute(ExtrasScripts.NavigatorHandlers);
        InstallPopover();
        Define("console", ConsoleObject());
        if (_options.PrinceCompatibility)
        {
            InstallApi(BuildLogApi());
            Define("Prince", PrinceObject());
        }
        Define("performance", PerformanceObject());
        if (FramesParent is not null && Services.DocumentAddress is null) Define("history", HistoryObject());
        else InstallNavigation();

        Js.Method(Engine, global, "setTimeout", 2, (_, args) =>
            Js.Num(AddTimer(Js.Arg(args, 0), TypeConverter.ToNumber(Js.Arg(args, 1)), [.. args.Skip(2)], repeat: false, frame: false)));
        Js.Method(Engine, global, "setInterval", 2, (_, args) =>
            Js.Num(AddTimer(Js.Arg(args, 0), TypeConverter.ToNumber(Js.Arg(args, 1)), [.. args.Skip(2)], repeat: true, frame: false)));
        Js.Method(Engine, global, "clearTimeout", 1, (_, args) => { ClearTimer(Js.Arg(args, 0)); return JsValue.Undefined; });
        Js.Method(Engine, global, "clearInterval", 1, (_, args) => { ClearTimer(Js.Arg(args, 0)); return JsValue.Undefined; });
        Js.Method(Engine, global, "requestAnimationFrame", 1, (_, args) => Js.Num(AddTimer(Js.Arg(args, 0), 0, [], repeat: false, frame: true)));
        Js.Method(Engine, global, "cancelAnimationFrame", 1, (_, args) => { ClearTimer(Js.Arg(args, 0)); return JsValue.Undefined; });
        Js.Method(Engine, global, "requestIdleCallback", 1, (_, args) => Js.Num(AddTimer(Js.Arg(args, 0), 1, [], repeat: false, frame: false)));
        Js.Method(Engine, global, "cancelIdleCallback", 1, (_, args) => { ClearTimer(Js.Arg(args, 0)); return JsValue.Undefined; });
        Js.Method(Engine, global, "queueMicrotask", 1, (_, args) =>
        {
            Engine.Evaluate("(function (f) { Promise.resolve().then(f); })").Call(JsValue.Undefined, [Js.Arg(args, 0)]);
            return JsValue.Undefined;
        });
        Js.Method(Engine, global, "getComputedStyle", 1, (_, args) =>
        {
            if (Js.Arg(args, 0) is not NodeObject { Node: DomElement element })
                throw TypeError("The argument is not an Element.");

            return new StyleObject(Engine, StylePrototype, DocumentOf(element).GetComputedStyle(element));
        });
        Js.Method(Engine, global, "matchMedia", 1, (_, args) =>
        {
            var query = Js.AsText(Js.Arg(args, 0));
            var list = Js.NewObject(Engine);
            Js.Value(list, "media", Js.Str(query));
            Js.Value(list, "matches", Js.Bool(query.Contains("print", StringComparison.OrdinalIgnoreCase) || query.Contains("scripting", StringComparison.OrdinalIgnoreCase)));
            Js.Method(Engine, list, "addEventListener", 2, (_, _) => JsValue.Undefined);
            Js.Method(Engine, list, "removeEventListener", 2, (_, _) => JsValue.Undefined);
            Js.Method(Engine, list, "addListener", 1, (_, _) => JsValue.Undefined);
            Js.Method(Engine, list, "removeListener", 1, (_, _) => JsValue.Undefined);
            return list;
        });
        Js.Method(Engine, global, "atob", 1, (_, args) =>
        {
            if (args.Length == 0)
                throw TypeError("Failed to execute 'atob' on 'Window': 1 argument required, but only 0 present.");

            // The forgiving-base64 decode of the Infra standard.
            var input = new StringBuilder();
            foreach (var c in Js.AsText(args[0]))
            {
                if (c is not (' ' or '\t' or '\n' or '\f' or '\r'))
                    input.Append(c);
            }

            var text = input.ToString();
            if (text.Length % 4 == 0 && text.EndsWith("==", StringComparison.Ordinal))
                text = text[..^2];
            else if (text.Length % 4 == 0 && text.EndsWith('='))
                text = text[..^1];

            if (text.Length % 4 == 1 || text.Any(c => !(c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '+' or '/')))
                throw DomError("InvalidCharacterError", "The string to be decoded is not correctly encoded.");

            try
            {
                return Js.Str(Encoding.Latin1.GetString(Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '='))));
            }
            catch (FormatException)
            {
                throw DomError("InvalidCharacterError", "The string to be decoded is not correctly encoded.");
            }
        });
        Js.Method(Engine, global, "btoa", 1, (_, args) =>
        {
            if (args.Length == 0)
                throw TypeError("Failed to execute 'btoa' on 'Window': 1 argument required, but only 0 present.");

            var text = Js.AsText(args[0]);
            if (text.Any(c => c > 255))
                throw DomError("InvalidCharacterError", "The string to be encoded contains characters outside of the Latin1 range.");

            return Js.Str(Convert.ToBase64String(Encoding.Latin1.GetBytes(text)));
        });
        foreach (var no in new[] { "alert", "focus", "blur", "print", "stop" })
            Js.Method(Engine, global, no, 0, (_, _) => JsValue.Undefined);

        // The page is scrolled by the host, which is told where a script asked for (DomDocument.RequestScroll); window.scrollX and scrollY read back what was asked for.
        double scrollX = 0, scrollY = 0;
        (double? Left, double? Top) ScrollArguments(JsValue[] args)
        {
            double? Number(JsValue value) => value.IsUndefined() ? null : double.IsFinite(value.AsNumber()) ? value.AsNumber() : 0;
            if (args.Length > 0 && args[0].IsObject())
            {
                var options = args[0].AsObject();
                return (Number(options.Get("left")), Number(options.Get("top")));
            }

            return (Number(Js.Arg(args, 0)), Number(Js.Arg(args, 1)));
        }

        foreach (var name in new[] { "scrollTo", "scroll" })
        {
            Js.Method(Engine, global, name, 0, (_, args) =>
            {
                var (left, top) = ScrollArguments(args);
                scrollX = Math.Max(0, left ?? scrollX);
                scrollY = Math.Max(0, top ?? scrollY);
                if (!_dispatchingInput) Services.RequestScroll(scrollX, scrollY);
                return JsValue.Undefined;
            });
        }

        Js.Method(Engine, global, "scrollBy", 0, (_, args) =>
        {
            var (left, top) = ScrollArguments(args);
            scrollX = Math.Max(0, scrollX + (left ?? 0));
            scrollY = Math.Max(0, scrollY + (top ?? 0));
            if (!_dispatchingInput) Services.RequestScroll(scrollX, scrollY);
            return JsValue.Undefined;
        });

        // window.open: an address that is not a URL is a SyntaxError. The name chooses a window that exists (a frame or an opened window) and navigates it, else a new auxiliary
        // browsing context is opened beside the page and the host is told; what comes back is the new window, which the host's page may later fill.
        InstallWindowOpening(global);

        Js.Method(Engine, global, "confirm", 1, (_, _) => JsBoolean.False);
        Js.Method(Engine, global, "prompt", 1, (_, _) => JsValue.Null);

        // The viewport the host laid the page out for: read when asked, since a host that resizes loads the document again.
        foreach (var name in new[] { "innerWidth", "outerWidth" })
            Js.Accessor(Engine, global, name, _ => Js.Num(FramesParent is null ? Services.ViewportSize.Width : ViewportOf(Document).Width), (_, _) => { });
        foreach (var name in new[] { "innerHeight", "outerHeight" })
            Js.Accessor(Engine, global, name, _ => Js.Num(FramesParent is null ? Services.ViewportSize.Height : ViewportOf(Document).Height), (_, _) => { });
        Define("devicePixelRatio", Js.Num(1));
        foreach (var name in new[] { "scrollX", "pageXOffset" })
            Js.Accessor(Engine, global, name, _ => Js.Num(scrollX));
        foreach (var name in new[] { "scrollY", "pageYOffset" })
            Js.Accessor(Engine, global, name, _ => Js.Num(scrollY));
        Define("screenX", Js.Num(0));
        Define("screenY", Js.Num(0));
        Define("isSecureContext", Services.BaseUri is { IsAbsoluteUri: true, Scheme: "https" } ? JsBoolean.True : JsBoolean.False);

        // The screen: the one the viewport above is a window on.
        var screen = Js.NewObject(Engine);
        foreach (var (name, value) in new (string, double)[] { ("availLeft", 0), ("availTop", 0), ("colorDepth", 24), ("pixelDepth", 24) })
            Js.Value(screen, name, Js.Num(value));
        foreach (var name in new[] { "width", "availWidth" })
            Js.Accessor(Engine, screen, name, _ => Js.Num(Services.ViewportSize.Width));
        foreach (var name in new[] { "height", "availHeight" })
            Js.Accessor(Engine, screen, name, _ => Js.Num(Services.ViewportSize.Height));
        var orientation = Js.NewObject(Engine);
        Js.Value(orientation, "type", Js.Str("landscape-primary"));
        Js.Value(orientation, "angle", Js.Num(0));
        Js.Value(screen, "orientation", orientation);
        Define("screen", screen);

        var css = Js.NewObject(Engine);
        Js.Method(Engine, css, "supports", 2, (_, args) =>
        {
            if (args.Length >= 2)
                return Js.Bool(Services.SupportsDeclaration(Js.AsText(args[0]), Js.AsText(args[1])));

            // One argument is a condition: a single declaration in parentheses is judged, anything else is taken as supported.
            var condition = args.Length == 0 ? string.Empty : Js.AsText(args[0]).Trim();
            if (condition.StartsWith('(') && condition.EndsWith(')') && condition.IndexOf('(', 1) < 0 && condition.IndexOf(':') is var colon and > 1)
                return Js.Bool(Services.SupportsDeclaration(condition[1..colon], condition[(colon + 1)..^1]));

            return Js.Bool(condition.Length > 0);
        });
        Js.Method(Engine, css, "escape", 1, (_, args) => Js.Str(Js.AsText(Js.Arg(args, 0))));
        foreach (var unit in new[] { "number", "percent", "em", "ex", "ch", "rem", "vw", "vh", "vmin", "vmax", "cm", "mm", "in", "pt", "pc", "px", "Q", "deg", "grad", "rad", "turn", "s", "ms", "Hz", "kHz", "dpi", "dpcm", "dppx", "fr" })
        {
            var captured = unit;
            Js.Method(Engine, css, captured, 1, (_, args) => TypedOm().Get("factories").AsObject().Get(captured).Call(JsValue.Undefined, [Js.Arg(args, 0)]));
        }

        Define("CSS", css);

        foreach (var name in new[] { "PerformanceObserver" })
            Define(name, ObserverConstructor(name));

        return window;
    }

    private ObjectInstance ObserverConstructor(string name)
    {
        var prototype = Js.NewObject(Engine);
        foreach (var method in new[] { "observe", "unobserve", "disconnect" })
            Js.Method(Engine, prototype, method, 1, (_, _) => JsValue.Undefined);

        Js.Method(Engine, prototype, "takeRecords", 0, (_, _) => Js.Array(Engine, []));
        return Js.Constructor(Engine, name, prototype, 1, (_, _, _) =>
        {
            var observer = Js.NewObject(Engine);
            observer.Prototype = prototype;
            return observer;
        });
    }

    private ObjectInstance LocationObject()
    {
        var uri = Services.BaseUri;
        var location = Js.NewObject(Engine);
        Js.Value(location, "href", Js.Str(uri?.AbsoluteUri ?? "about:blank"));
        Js.Value(location, "origin", Js.Str(uri is { IsAbsoluteUri: true } && uri.Scheme is "http" or "https" ? uri.GetLeftPart(UriPartial.Authority) : "null"));
        Js.Value(location, "protocol", Js.Str(uri is null ? "about:" : uri.Scheme + ":"));
        Js.Value(location, "host", Js.Str(uri?.Authority ?? string.Empty));
        Js.Value(location, "hostname", Js.Str(uri?.Host ?? string.Empty));
        Js.Value(location, "port", Js.Str(uri is { IsDefaultPort: false } ? uri.Port.ToString() : string.Empty));
        Js.Value(location, "pathname", Js.Str(uri?.AbsolutePath ?? "blank"));
        Js.Value(location, "search", Js.Str(uri?.Query ?? string.Empty));
        Js.Value(location, "hash", Js.Str(uri?.Fragment ?? string.Empty));
        Js.Method(Engine, location, "toString", 0, (_, _) => Js.Str(uri?.AbsoluteUri ?? "about:blank"));
        foreach (var no in new[] { "assign", "replace", "reload" })
            Js.Method(Engine, location, no, 1, (_, _) => JsValue.Undefined);

        return location;
    }

    private ObjectInstance NavigatorObject()
    {
        var navigator = Js.NewObject(Engine);
        // The same string the host sends as the User-Agent header, so a page that compares the two (an ad stack's bot checks do) finds them alike.
        var userAgent = PeachBrackets.HostResourceLoader.UserAgent;
        Js.Value(navigator, "userAgent", Js.Str(userAgent));
        Js.Value(navigator, "appVersion", Js.Str(userAgent.StartsWith("Mozilla/", StringComparison.Ordinal) ? userAgent["Mozilla/".Length..] : userAgent));
        Js.Value(navigator, "appName", Js.Str("Netscape"));
        Js.Value(navigator, "vendor", Js.Str("Google Inc."));
        Js.Value(navigator, "platform", Js.Str(userAgent.Contains("Windows", StringComparison.Ordinal) ? "Win32" : userAgent.Contains("Macintosh", StringComparison.Ordinal) ? "MacIntel" : userAgent.Contains("Android", StringComparison.Ordinal) ? "Linux armv81" : "Linux x86_64"));
        Js.Value(navigator, "language", Js.Str("en-US"));
        Js.Value(navigator, "languages", Js.Array(Engine, [Js.Str("en-US")]));
        Js.Value(navigator, "onLine", JsBoolean.True);
        Js.Value(navigator, "cookieEnabled", JsBoolean.True);
        // What a browser reports of the machine: the processor count as it is, and the memory in the bucket Chromium rounds it to (8 GiB is its ceiling).
        Js.Value(navigator, "hardwareConcurrency", Js.Num(Math.Clamp(Environment.ProcessorCount, 1, 16)));
        Js.Value(navigator, "deviceMemory", Js.Num(8));

        // User-agent client hints, which ad stacks send to the server as the `uach` of a request; they say what the User-Agent string does.
        var windows = userAgent.Contains("Windows", StringComparison.Ordinal);
        var android = userAgent.Contains("Android", StringComparison.Ordinal);
        var platformName = windows ? "Windows" : userAgent.Contains("Macintosh", StringComparison.Ordinal) ? "macOS" : android ? "Android" : "Linux";
        var major = "156";
        var marker = userAgent.IndexOf("Chrome/", StringComparison.Ordinal);
        if (marker >= 0)
            major = new string([.. userAgent[(marker + 7)..].TakeWhile(char.IsDigit)]);

        Js.Value(navigator, "userAgentData", Engine.Evaluate("""
            (function (platform, major, mobile, architecture, bitness, platformVersion) {
                var brands = [{ brand: "Chromium", version: major }, { brand: "Not.A/Brand", version: "99" }];
                var full = [{ brand: "Chromium", version: major + ".0.0.0" }, { brand: "Not.A/Brand", version: "99.0.0.0" }];
                var data = {
                    brands: brands, mobile: mobile, platform: platform,
                    getHighEntropyValues: function (hints) {
                        var all = { architecture: architecture, bitness: bitness, brands: brands, formFactors: [mobile ? "Mobile" : "Desktop"], fullVersionList: full,
                            model: "", platformVersion: platformVersion, uaFullVersion: major + ".0.0.0", wow64: false };
                        var out = { brands: brands, mobile: mobile, platform: platform };
                        (hints || []).forEach(function (h) { if (h in all) out[h] = all[h]; });
                        return Promise.resolve(out);
                    },
                    toJSON: function () { return { brands: brands, mobile: mobile, platform: platform }; }
                };
                return data;
            })
            """).AsObject().Call(JsValue.Undefined, [Js.Str(platformName), Js.Str(major), android ? JsBoolean.True : JsBoolean.False,
                Js.Str(android ? "" : "x86"), Js.Str(android ? "" : "64"), Js.Str(windows ? "10.0.0" : android ? "10.0.0" : platformName == "macOS" ? "10.15.7" : "6.0.0")]));
        return navigator;
    }

    private ObjectInstance HistoryObject()
    {
        var history = Js.NewObject(Engine);
        Js.Value(history, "length", Js.Num(1));
        foreach (var no in new[] { "pushState", "replaceState", "back", "forward", "go" })
            Js.Method(Engine, history, no, 1, (_, _) => JsValue.Undefined);

        return history;
    }

    private ObjectInstance PerformanceObject()
    {
        var performance = Js.NewObject(Engine);
        // The clock is virtual and stands still while a script runs, so a script that waits for time to pass (while (performance.now() - start < 200) {}) would
        // never end. Each read moves it on by 5 microseconds, the resolution a browser coarsens this clock to; the timers' own clock is not touched.
        Js.Method(Engine, performance, "now", 0, (_, _) => Js.Num(NowMs + (++_clockReads * 0.005)));
        Js.Method(Engine, performance, "mark", 1, (_, _) => JsValue.Undefined);
        Js.Method(Engine, performance, "measure", 1, (_, _) => JsValue.Undefined);
        Js.Method(Engine, performance, "getEntriesByType", 1, (_, _) => Js.Array(Engine, []));
        Js.Method(Engine, performance, "getEntriesByName", 1, (_, _) => Js.Array(Engine, []));
        Js.Method(Engine, performance, "getEntries", 0, (_, _) => Js.Array(Engine, []));
        Js.Value(performance, "timeOrigin", Js.Num(0));

        // The legacy navigation timing a page's analytics reads: every moment is the start of the (virtual) clock.
        var timing = Js.NewObject(Engine);
        foreach (var name in new[]
        {
            "navigationStart", "unloadEventStart", "unloadEventEnd", "redirectStart", "redirectEnd", "fetchStart", "domainLookupStart", "domainLookupEnd",
            "connectStart", "connectEnd", "secureConnectionStart", "requestStart", "responseStart", "responseEnd", "domLoading", "domInteractive",
            "domContentLoadedEventStart", "domContentLoadedEventEnd", "domComplete", "loadEventStart", "loadEventEnd",
        })
            Js.Value(timing, name, Js.Num(0));
        Js.Value(performance, "timing", timing);
        return performance;
    }

    private ObjectInstance ConsoleObject()
    {
        var console = Js.NewObject(Engine);
        foreach (var level in new[] { "log", "info", "warn", "error", "debug", "trace" })
        {
            var captured = level;
            Js.Method(Engine, console, level, 0, (_, args) =>
            {
                WriteLog(captured switch
                {
                    "warn" => LogLevel.Warning,
                    "error" => LogLevel.Error,
                    "debug" or "trace" => LogLevel.Debug,
                    _ => LogLevel.Information,
                }, ScriptLogEvents.Message, string.Join(' ', args.Select(Js.AsText)));
                return JsValue.Undefined;
            });
        }

        Js.Method(Engine, console, "assert", 1, (_, args) =>
        {
            if (!TypeConverter.ToBoolean(Js.Arg(args, 0)))
                WriteLog(LogLevel.Error, ScriptLogEvents.Message, "Assertion failed: " + string.Join(' ', args.Skip(1).Select(Js.AsText)));

            return JsValue.Undefined;
        });
        foreach (var no in new[] { "clear", "group", "groupEnd", "groupCollapsed", "time", "timeEnd", "table", "dir", "count" })
            Js.Method(Engine, console, no, 0, (_, _) => JsValue.Undefined);

        return console;
    }

}
