using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using PeachBrackets.Dom;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// The scripts of an iframe's document. A frame is another engine (a runtime over the frame's document) that the page's runtime drives from its own loop, as it does a worker: its
/// messages, its timers and its requests are played on the same virtual clock, so a run is deterministic and needs no threads. The windows see one another through bridges
/// (<see cref="BridgeObject"/>), which are what the origin rules stand in front of; a message between them is text, as it is for a worker.
/// </summary>
internal sealed partial class ScriptRuntime
{
    private const int MaxFrameScriptDepth = 4;

    private ScriptRuntime? _framesParent;
    private int _frameScriptDepth;
    private readonly List<ScriptRuntime> _frameRuntimes = [];
    private readonly Queue<(string Text, string Origin, ScriptRuntime Source)> _frameInbox = new();

    /// <summary>The runtime of the page this frame's window is in, or null for the page itself.</summary>
    private ScriptRuntime? FramesParent => _framesParent;

    private ScriptRuntime TopRuntime => _framesParent?.TopRuntime ?? this;

    /// <summary>
    /// Gives an iframe's document its own engine and runs its scripts, or returns null when it has none to run (no scripting for author scripts, a sandbox that does not allow them,
    /// a document with no script element, frames nested too deep). The window the page's script sees is the new engine's global, bridged.
    /// </summary>
    private ScriptRuntime? StartFrameRuntime(DomNode element, DomDocument loaded, Uri? address, ScriptOrigin origin, PeachBrackets.Security.SandboxingFlags sandbox)
    {
        if (!_options.RunAuthorScripts || !PeachBrackets.Security.Sandboxing.AllowsScripts(sandbox) || _frameScriptDepth >= MaxFrameScriptDepth
            // A blank frame has no script yet, but a page writes its content (an ad into a friendly frame) and the scripts in what it writes run in the frame's own window.
            || (loaded.QuerySelector("script") is null && !_blankDocuments.Contains(loaded)))
            return null;

        var services = ServicesOf(loaded);
        services.DocumentAddress = address;
        var child = new ScriptRuntime(services, _options, _cancellation)
        {
            NowMs = NowMs,
            _framesParent = this,
            _frameElementNode = element,
            _frameScriptDepth = _frameScriptDepth + 1,
            _pageOrigin = origin,
        };
        services.HostState = child;
        child._viewports[loaded] = FrameViewport(element);
        _frameRuntimes.Add(child);

        var sameOrigin = ScriptOrigin.Same(origin, PageOrigin);
        var topRuntime = TopRuntime;
        JsValue ParentWindow(ScriptRuntime from) => CrossConvert(from.Engine.Global, from, child);
        var parentWindow = ParentWindow(this);
        var topWindow = ReferenceEquals(topRuntime, this) ? parentWindow : ParentWindow(topRuntime);
        if (!sameOrigin)
        {
            // What the frame sees of the page around it is as walled off as what the page sees of the frame.
            parentWindow = child.CrossOriginWindow((ObjectInstance)parentWindow);
            topWindow = ReferenceEquals(topRuntime, this) ? parentWindow : child.CrossOriginWindow((ObjectInstance)topWindow);
        }

        child.Engine.Evaluate("""
            (function (global, parent, top, element, name) {
                function define(key, value) { Object.defineProperty(global, key, { value: value, writable: true, configurable: true, enumerable: true }); }
                define("parent", parent);
                define("top", top);
                define("frameElement", element);
                if (name) define("name", name);
            })
            """).AsObject().Call(JsValue.Undefined, [child.Engine.Global, parentWindow, topWindow, sameOrigin ? child.Wrap(element) : JsValue.Null, Js.Str(element.GetAttribute("name") ?? string.Empty)]);

        child.RunAsync(playTimers: false).AsTask().GetAwaiter().GetResult();
        return child;
    }

    // The runtime of the frame that shows a document, wherever in the tree of frames it is.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DomDocument, ScriptRuntime> s_documentOwners = new();

    // True when this runtime is the one that serves the document (it claimed it first); false when another runtime's engine already does.
    private bool ClaimDocument(DomDocument document) => ReferenceEquals(s_documentOwners.GetValue(document, _ => this), this);

    private ScriptRuntime? FrameRuntimeOf(DomDocument document) => TopRuntime.FindFrameRuntimeIn(document);

    private ScriptRuntime? FindFrameRuntimeIn(DomDocument document)
    {
        foreach (var child in _frameRuntimes)
        {
            if (ReferenceEquals(child.Document, document))
                return child;

            if (child.FindFrameRuntimeIn(document) is { } nested)
                return nested;
        }

        return null;
    }

    /// <summary>
    /// Runs the scripts a page has just written into this frame's document (<c>document.write</c> then <c>close</c>) and tells the window it has loaded, as a document finishing its parse does.
    /// The fetch of an external script waits here: the writer's call returns when the document is complete.
    /// </summary>
    internal void RunWrittenScripts()
    {
        if (_options.RunAuthorScripts)
        {
            Document.ScriptExecutor ??= new Executor(this);
            Document.RunScriptsAsync().AsTask().GetAwaiter().GetResult();
        }

        RunMicrotasks();
        FireEvent(DocumentObject, "DOMContentLoaded", bubbles: true, cancelable: false);
        FireEvent(Window, "load", bubbles: false, cancelable: false);
        RunMicrotasks();
    }

    /// <summary>The <c>postMessage</c> a window of another engine hands this one: encoded here, because the sender's engine has the data, and delivered in the other's next turn.</summary>
    internal JsValue PostMessageTo(ScriptRuntime target)
    {
        var sender = this;
        return Js.Function(Engine, "postMessage", 1, (_, args) =>
        {
            if (args.Length < 1)
                throw TypeError("Failed to execute 'postMessage' on 'Window': 1 argument required, but only 0 present.");

            LoadWebBundle();
            var targetOrigin = Js.Arg(args, 1);
            var transfer = Js.Arg(args, 2);
            if (targetOrigin is ObjectInstance options)
            {
                transfer = options.Get("transfer");
                targetOrigin = options.Get("targetOrigin");
            }

            var wanted = targetOrigin.IsUndefined() ? "/" : Js.AsText(targetOrigin);
            var deliver = true;
            if (wanted != "*")
            {
                if (wanted == "/")
                {
                    deliver = ScriptOrigin.Same(sender.PageOrigin, target.PageOrigin);
                }
                else
                {
                    if (!Uri.TryCreate(wanted, UriKind.Absolute, out var wantedUri))
                        throw DomError("SyntaxError", $"Invalid target origin '{wanted}' in a call to 'postMessage'.");

                    deliver = !target.PageOrigin.Opaque && ScriptOrigin.Same(ScriptOrigin.Of(wantedUri), target.PageOrigin);
                }
            }

            var text = _workerCodec!.Get("encode").Call(_workerCodec, [Js.Arg(args, 0), transfer]);
            if (deliver)
                target._frameInbox.Enqueue((text.ToString(), PageOrigin.Opaque ? "null" : PageOrigin.Serialized, sender));

            return JsValue.Undefined;
        });
    }

    // Hands the messages other windows posted to this one to its listeners; true when there were any.
    private bool DeliverFrameMessages()
    {
        var any = false;
        if (_frameInbox.Count > 0)
            LoadWebBundle();

        while (_frameInbox.Count > 0 && _workerCodec is not null)
        {
            var (text, origin, source) = _frameInbox.Dequeue();
            // The window a message came from is the one the receiver holds for that frame (event.source === frame.contentWindow), the walled-off stand-in when it is of another origin.
            JsValue sourceWindow;
            if (source._framesParent == this && source._frameElementNode is { } holder && _frameWindowProxy is { } proxyOf && Wrap(holder) is NodeObject holderElement)
            {
                // The window of a frame of this page is the one object its element gives, whatever it has navigated to.
                sourceWindow = proxyOf(holderElement);
            }
            else if (source.Services.BrowsingContext is { IsAuxiliary: true } popupContext && ReferenceEquals(popupContext.Owner, source) && _popupProxies.TryGetValue(popupContext, out var popupWindow))
            {
                // The window of a popup this page opened is the one object window.open gave it.
                sourceWindow = popupWindow;
            }
            else
            {
                sourceWindow = CrossConvert(source.Engine.Global, source, this);
                if (!ScriptOrigin.Same(source.PageOrigin, PageOrigin) && sourceWindow is ObjectInstance sourceObject)
                    sourceWindow = CrossOriginWindow(sourceObject);
            }

            Call(_workerCodec.Get("toFrameGlobal"), _workerCodec, Js.Str(text), Js.Str(origin), sourceWindow);
            any = true;
        }

        return any;
    }

    // Plays what the frames of this runtime have to do by a time: their messages, requests and timers, and those of the frames inside them.
    private async ValueTask<bool> PumpFramesAsync(double until)
    {
        if (_frameRuntimes.Count == 0)
            return false;

        var progressed = false;
        foreach (var child in _frameRuntimes.ToList())
        {
            for (var round = 0; round < 10_000; round++)
            {
                var step = child.DeliverPortMessages() | child.DeliverFrameMessages();
                await child.DeliverRequestsAsync();
                step |= await child.PumpWorkersAsync(until);
                step |= await child.PumpFramesAsync(until);
                step |= child.RunDueTimers(until);
                if (!step)
                    break;

                progressed = true;
            }

            child.NowMs = Math.Max(child.NowMs, until);
        }

        return progressed;
    }

    // When a frame next has something to do (its next timer), for a page that has nothing else to wait for.
    private double? NextFrameWake()
    {
        double? wake = null;
        foreach (var child in _frameRuntimes)
        {
            if (child._timers.Count > 0)
            {
                var due = child._timers.Min(t => t.Due);
                wake = wake is null ? due : Math.Min(wake.Value, due);
            }

            foreach (var nested in new[] { child.NextWorkerWake(), child.NextFrameWake() })
            {
                if (nested is { } value)
                    wake = wake is null ? value : Math.Min(wake.Value, value);
            }
        }

        return wake;
    }
}
