using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Descriptors;
using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

internal sealed partial class ScriptRuntime
{
    // The event types that get an on<type> property on every element, the document and the window.
    private static readonly string[] HandlerTypes =
    [
        "click", "dblclick", "mousedown", "mouseup", "mouseover", "mouseout", "mousemove", "mouseenter", "mouseleave", "contextmenu", "wheel",
        "keydown", "keyup", "keypress", "input", "change", "submit", "reset", "focus", "blur", "focusin", "focusout", "select",
        "load", "error", "abort", "scroll", "resize", "pointerdown", "pointerup", "pointermove", "touchstart", "touchend", "touchmove",
        "transitionend", "transitionstart", "transitionrun", "transitioncancel", "animationstart", "animationend", "animationiteration", "animationcancel",
        "copy", "cut", "paste", "readystatechange", "complete", "paint", "elementgeometryupdate", "visibilitychange", "hashchange", "popstate", "pageshow", "pagehide", "unload", "beforeunload", "message", "toggle",
        // The media events GlobalEventHandlers names, which a media element's script listens for with the attribute as often as with addEventListener.
        "loadstart", "progress", "suspend", "emptied", "stalled", "loadedmetadata", "loadeddata", "canplay", "canplaythrough", "playing", "waiting", "seeking", "seeked",
        "ended", "durationchange", "timeupdate", "play", "pause", "ratechange", "volumechange",
    ];

    // Events that go to the window when written as attributes of the body.
    private static readonly HashSet<string> BodyForwarded =
        ["load", "error", "resize", "scroll", "hashchange", "popstate", "pageshow", "pagehide", "unload", "beforeunload", "message", "blur", "focus"];

    private ObjectInstance EventTargetPrototype = null!;
    private ObjectInstance EventPrototype = null!;
    private readonly Dictionary<string, ObjectInstance> _eventPrototypes = [];

    public EventObject CreateEvent(string type, bool bubbles, bool cancelable) => MakeEventObject(EventPrototype, "Event", type, new EventInit { Bubbles = bubbles, Cancelable = cancelable }, null);

    private void InstallEventPrototypes(ObjectInstance objectPrototype)
    {
        EventTargetPrototype = new JsObject(Engine);
        EventTargetPrototype.Prototype = objectPrototype;

        Js.Method(Engine, EventTargetPrototype, "addEventListener", 2, (self, args) =>
        {
            var target = Target(self);
            var type = Js.AsText(Js.Arg(args, 0));
            var callback = Js.Arg(args, 1);
            if (Js.IsNullish(callback))
                return JsValue.Undefined;

            var capture = false;
            var once = false;
            bool? passive = null;
            IAbortSignalSource? signal = null;
            var options = Js.Arg(args, 2);
            if (options.IsObject())
            {
                capture = Jint.Runtime.TypeConverter.ToBoolean(options.AsObject().Get("capture"));
                once = Jint.Runtime.TypeConverter.ToBoolean(options.AsObject().Get("once"));
                if (options.AsObject().Get("passive") is { } passiveValue && !passiveValue.IsUndefined())
                    passive = Jint.Runtime.TypeConverter.ToBoolean(passiveValue);
                if (options.AsObject().Get("signal") is { } signalValue && signalValue.IsObject())
                    signal = new JsAbortSignal(this, signalValue.AsObject());
            }
            else if (!options.IsUndefined())
            {
                capture = Jint.Runtime.TypeConverter.ToBoolean(options);
            }

            // The target decides the default for passive (touchstart, touchmove, wheel on the window, the document, its element and body).
            target.Core.AddEventListener(type, new JsEventListener(this, callback), new AddEventListenerOptions { Capture = capture, Once = once, Passive = passive, Signal = signal });
            return JsValue.Undefined;
        });

        Js.Method(Engine, EventTargetPrototype, "removeEventListener", 2, (self, args) =>
        {
            var capture = Js.Arg(args, 2) is var options && options.IsObject()
                ? Jint.Runtime.TypeConverter.ToBoolean(options.AsObject().Get("capture"))
                : Jint.Runtime.TypeConverter.ToBoolean(Js.Arg(args, 2));
            if (!Js.IsNullish(Js.Arg(args, 1)))
                Target(self).Core.RemoveEventListener(Js.AsText(Js.Arg(args, 0)), new JsEventListener(this, Js.Arg(args, 1)), capture);

            return JsValue.Undefined;
        });

        Js.Method(Engine, EventTargetPrototype, "dispatchEvent", 1, (self, args) =>
        {
            if (Js.Arg(args, 0) is not EventObject ev)
                throw TypeError("Failed to execute 'dispatchEvent' on 'EventTarget': parameter 1 is not of type 'Event'.");

            return Js.Bool(DispatchEvent(Target(self), ev));
        });

        foreach (var type in HandlerTypes)
        {
            var captured = type;
            Js.Accessor(Engine, EventTargetPrototype, "on" + captured,
                self => HandlerFor(Target(self), captured) ?? JsValue.Null,
                (self, value) =>
                {
                    if (Js.IsCallable(value)) Target(self).Handlers[captured] = value;
                    else Target(self).Handlers.Remove(captured);
                });
        }

        EventPrototype = new JsObject(Engine);
        EventPrototype.Prototype = objectPrototype;
        Js.Accessor(Engine, EventPrototype, "type", self => Js.Str(Ev(self).EventType));
        Js.Accessor(Engine, EventPrototype, "target", self => Expose(TargetOf(Ev(self).Core.Target)));
        Js.Accessor(Engine, EventPrototype, "srcElement", self => Expose(TargetOf(Ev(self).Core.Target)));
        Js.Accessor(Engine, EventPrototype, "currentTarget", self => Expose(TargetOf(Ev(self).Core.CurrentTarget)));
        Js.Accessor(Engine, EventPrototype, "eventPhase", self => Js.Num(Ev(self).Phase));
        Js.Accessor(Engine, EventPrototype, "bubbles", self => Js.Bool(Ev(self).Bubbles));
        Js.Accessor(Engine, EventPrototype, "composed", self => Js.Bool(Ev(self).Composed));
        Js.Accessor(Engine, EventPrototype, "cancelable", self => Js.Bool(Ev(self).Cancelable));
        Js.Accessor(Engine, EventPrototype, "defaultPrevented", self => Js.Bool(Ev(self).DefaultPrevented));
        Js.Accessor(Engine, EventPrototype, "isTrusted", self => Js.Bool(Ev(self).IsTrusted));
        Js.Accessor(Engine, EventPrototype, "timeStamp", self => Js.Num(Ev(self).TimeStamp));
        Js.Method(Engine, EventPrototype, "preventDefault", 0, (self, _) =>
        {
            Ev(self).Core.PreventDefault();
            return JsValue.Undefined;
        });
        Js.Method(Engine, EventPrototype, "stopPropagation", 0, (self, _) =>
        {
            Ev(self).Core.StopPropagation();
            return JsValue.Undefined;
        });
        Js.Method(Engine, EventPrototype, "stopImmediatePropagation", 0, (self, _) =>
        {
            Ev(self).Core.StopImmediatePropagation();
            return JsValue.Undefined;
        });
        Js.Method(Engine, EventPrototype, "composedPath", 0, (self, _) => Js.Array(Engine, [.. Ev(self).Core.ComposedPath().Select(core => Expose(TargetOf(core)))]));
    }

    private TargetObject Target(JsValue self) =>
        self as TargetObject ?? (ReferenceEquals(self, Engine.Global) || self.IsUndefined() || self.IsNull() ? Window : throw TypeError("Illegal invocation"));

    // What a page sees for a target: the window is the global object.
    private JsValue Expose(TargetObject? target) => target is null ? JsValue.Null : target is WindowObject ? Engine.Global : target;

    private EventObject Ev(JsValue self) => self as EventObject ?? throw TypeError("Illegal invocation");

    /// <summary>Makes the <c>Event</c>-like constructors a page can call, one for each name, all sharing the event prototype chain.</summary>
    private void InstallEventConstructors()
    {
        foreach (var (name, parent, members) in EventInterfaces)
        {
            var prototype = name == "Event" ? EventPrototype : new JsObject(Engine);
            if (name != "Event") prototype.Prototype = _eventPrototypes[parent];

            var captured = name;
            _eventPrototypes[name] = prototype;
            var constructor = Js.Constructor(Engine, name, prototype, 1, (self, args, _) =>
            {
                if (args.Length == 0)
                    throw TypeError($"Failed to construct '{captured}': 1 argument required, but only 0 present.");

                var type = Js.AsText(Js.Arg(args, 0));
                var init = Js.Arg(args, 1);
                var bubbles = false;
                var cancelable = false;
                var composed = false;
                if (init.IsObject())
                {
                    bubbles = Jint.Runtime.TypeConverter.ToBoolean(init.AsObject().Get("bubbles"));
                    cancelable = Jint.Runtime.TypeConverter.ToBoolean(init.AsObject().Get("cancelable"));
                    composed = Jint.Runtime.TypeConverter.ToBoolean(init.AsObject().Get("composed"));
                }

                var ev = MakeEventObject((self as ObjectInstance)?.Prototype ?? prototype, captured, type, new EventInit { Bubbles = bubbles, Cancelable = cancelable, Composed = composed }, init.IsObject() ? init.AsObject() : null);
                var handled = ApplyEventMembers(ev, captured, init.IsObject() ? init.AsObject() : null);
                if (init.IsObject())
                {
                    foreach (var key in init.AsObject().GetOwnPropertyKeys())
                    {
                        if (key.IsString() && key.AsString() is var member && member is not ("bubbles" or "cancelable" or "composed") && !handled.Contains(member))
                            ev.FastSetProperty(member, new PropertyDescriptor(init.AsObject().Get(key), PropertyFlag.ConfigurableEnumerableWritable));
                    }
                }

                return ev;
            });

            Engine.Global.FastSetProperty(name, new PropertyDescriptor(constructor, PropertyFlag.Writable | PropertyFlag.Configurable));
        }
    }

    // The members each event interface adds to its parent's: name:default, where the default is n (null), 0, e (empty string), f (false) or a (empty array).
    private static readonly (string Name, string Parent, string Members)[] EventInterfaces =
    [
        ("Event", "", ""), ("CustomEvent", "Event", "detail:n"), ("UIEvent", "Event", "view:n detail:0"),
        ("MouseEvent", "UIEvent", "screenX:0 screenY:0 clientX:0 clientY:0 ctrlKey:f shiftKey:f altKey:f metaKey:f button:0 buttons:0 relatedTarget:n"),
        ("KeyboardEvent", "UIEvent", "key:e code:e location:0 repeat:f isComposing:f ctrlKey:f shiftKey:f altKey:f metaKey:f"),
        ("FocusEvent", "UIEvent", "relatedTarget:n"), ("InputEvent", "UIEvent", "data:n isComposing:f inputType:e"),
        ("PointerEvent", "MouseEvent", "pointerId:0 width:1 height:1 pressure:0 tangentialPressure:0 tiltX:0 tiltY:0 twist:0 pointerType:e isPrimary:f"),
        ("WheelEvent", "MouseEvent", "deltaX:0 deltaY:0 deltaZ:0 deltaMode:0"), ("DragEvent", "MouseEvent", "dataTransfer:n"),
        ("TouchEvent", "UIEvent", "ctrlKey:f shiftKey:f altKey:f metaKey:f"), ("CompositionEvent", "UIEvent", "data:e"), ("TextEvent", "UIEvent", "data:e"),
        ("TransitionEvent", "Event", "propertyName:e elapsedTime:0 pseudoElement:e"), ("AnimationEvent", "Event", "animationName:e elapsedTime:0 pseudoElement:e"),
        ("ErrorEvent", "Event", "message:e filename:e lineno:0 colno:0 error:n"), ("MessageEvent", "Event", "data:n origin:e lastEventId:e source:n ports:a"),
        ("ProgressEvent", "Event", "lengthComputable:f loaded:0 total:0"), ("ToggleEvent", "Event", "oldState:e newState:e source:n"), ("HashChangeEvent", "Event", "oldURL:e newURL:e"),
        ("ClipboardEvent", "Event", "clipboardData:n"), ("PageTransitionEvent", "Event", "persisted:f"), ("StorageEvent", "Event", "key:n oldValue:n newValue:n url:e storageArea:n"),
        ("BeforeUnloadEvent", "Event", "returnValue:e"), ("DeviceMotionEvent", "Event", "acceleration:n accelerationIncludingGravity:n rotationRate:n interval:0"),
        ("DeviceOrientationEvent", "Event", "alpha:n beta:n gamma:n absolute:f"),
    ];

    // Defines the members of an event interface (and its parents') on the event: the init dictionary's value converted to the member's type, or its default.
    private HashSet<string> ApplyEventMembers(EventObject ev, string interfaceName, ObjectInstance? init)
    {
        var handled = new HashSet<string>(StringComparer.Ordinal);
        var chain = new List<string>();
        for (var current = interfaceName; current.Length > 0; current = EventInterfaces.First(e => e.Name == current).Parent)
            chain.Insert(0, current);

        foreach (var interfaceInChain in chain)
        {
            foreach (var spec in EventInterfaces.First(e => e.Name == interfaceInChain).Members.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = spec.Split(':');
                var member = parts[0];
                var given = init is not null && init.Get(member) is { } value && !value.IsUndefined() ? value : (JsValue?)null;
                JsValue result = parts[1] switch
                {
                    "0" => Js.Num(given is { } n ? Jint.Runtime.TypeConverter.ToNumber(n) : 0),
                    "e" => Js.Str(given is { } t ? Js.AsText(t) : string.Empty),
                    "f" => Js.Bool(given is { } b && Jint.Runtime.TypeConverter.ToBoolean(b)),
                    "a" => given ?? Js.Array(Engine, []),
                    _ => given ?? JsValue.Null,
                };
                ev.FastSetProperty(member, new PropertyDescriptor(result, PropertyFlag.ConfigurableEnumerableWritable));
                handled.Add(member);
            }
        }

        return handled;
    }

    public void FireEvent(TargetObject target, string type, bool bubbles, bool cancelable)
    {
        // An event the runtime fires stands for the user agent (a load, a readystatechange): it is a trusted one.
        var made = CreateEvent(type, bubbles, cancelable);
        made.Trusted = true;
        DispatchEvent(target, made);
    }

    // A PageTransitionEvent (pageshow, pagehide) for a document that is not kept in a back/forward cache: persisted is false.
    private void FirePageTransition(string type)
    {
        var made = MakeEventObject(_eventPrototypes["PageTransitionEvent"], "PageTransitionEvent", type, new EventInit(), null);
        made.FastSetProperty("persisted", new PropertyDescriptor(Js.Bool(false), PropertyFlag.ConfigurableEnumerableWritable));
        made.Trusted = true;
        DispatchEvent(Window, made);
    }

    private bool _unloaded;

    /// <summary>Tells the page's frames, then its window, that the page is being left.</summary>
    internal void UnloadPage(bool navigating = true)
    {
        foreach (var child in _frameRuntimes.ToList())
            child.UnloadPage(navigating);

        UnloadDocument(navigating);
    }

    /// <summary>Tells the window its document is being left for another: <c>pagehide</c>, then <c>unload</c>, and no more of its timers or messages are played.</summary>
    internal void UnloadDocument(bool navigating = true)
    {
        // A handler that navigates must not make the document leave again: it is left once.
        if (_unloaded)
            return;

        _unloaded = true;
        if (navigating)
        {
            // A page may ask to be asked about leaving; there is nobody to ask here, so the event is delivered and its answer (returnValue, preventDefault) is not acted on.
            var asking = MakeEventObject(_eventPrototypes["BeforeUnloadEvent"], "BeforeUnloadEvent", "beforeunload", new EventInit { Cancelable = true }, null);
            asking.Trusted = true;
            DispatchEvent(Window, asking);
        }

        FirePageTransition("pagehide");
        FireEvent(Window, "unload", bubbles: false, cancelable: false);
        RunMicrotasks();
    }

    // The last events delivered, newest last, for the diagnostic a run ends with.
    private readonly Queue<string> _recentEvents = new();

    private string DescribeTarget(TargetObject target) => target switch
    {
        WindowObject => "window",
        NodeObject { Node: DomDocument } => "document",
        NodeObject { Node: DomElement element } => element.LocalName + (element.Id.Length > 0 ? "#" + element.Id : string.Empty),
        NodeObject { Node: var node } => node.NodeName.ToLowerInvariant(),
        _ => "target",
    };

    // The script objects of the events the DOM sends, so a listener sees one object for an event whoever made it.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Event, EventObject> _eventObjects = new();

    // The script objects of the event targets that are not nodes (the window, EventTarget instances, host objects), by their DOM target.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<EventTarget, TargetObject> _coreTargets = new();

    /// <summary>Makes the script object of a target that is not a node, with a DOM event target behind it that finds its on&lt;type&gt; handlers here.</summary>
    private TargetObject NewTarget(ObjectInstance prototype)
    {
        var core = new EventTarget();
        var target = new TargetObject(Engine, prototype, core);
        _coreTargets.Add(core, target);
        core.HandlerResolver = type => HandlerListener(target, type);
        return target;
    }

    private EventListener? HandlerListener(TargetObject? target, string type) => target is not null && HandlerFor(target, type) is { } handler ? new JsHandlerListener(this, handler) : null;

    // The documents whose handlers and link clicks this runtime serves: those whose nodes a script has seen.
    private readonly HashSet<DomDocument> _servedDocuments = [];

    private void Serve(DomDocument document)
    {
        // A document answers to the one runtime that claimed it first: a frame's runtime that wraps the page's iframe element must not take the page's events over.
        if (!_servedDocuments.Add(document) || !ClaimDocument(document))
            return;

        document.EventHandlerResolver = (core, type) => HandlerListener(TargetOf(core), type);
        document.LinkActivated += ActivateLink;
        document.FormSubmitted += SubmitForm;
    }

    /// <summary>The script object of a DOM event target, or null for one a script has not seen and cannot (a node of another document).</summary>
    internal TargetObject? TargetOf(EventTarget? core)
    {
        switch (core)
        {
            case null:
                return null;
            case PeachBrackets.Dom.Node:
                return AsNode(core) is { } node ? Wrap(node) : null;
            default:
                return _coreTargets.TryGetValue(core, out var target) ? target : null;
        }
    }

    private static EventTarget? RelatedOf(Event core) => core switch
    {
        MouseEvent mouse => mouse.RelatedTarget,
        FocusEvent focus => focus.RelatedTarget,
        _ => null,
    };

    // relatedTarget is a property of the event a script reads where the dispatch is: what the stop it is at makes of it.
    private void SyncRelatedTarget(EventObject ev)
    {
        if (ev.Core is MouseEvent or FocusEvent && ev.GetOwnProperty("relatedTarget") is not null)
            ev.FastSetProperty("relatedTarget", new PropertyDescriptor(Expose(TargetOf(RelatedOf(ev.Core))), PropertyFlag.ConfigurableEnumerableWritable));
    }

    private static string InterfaceOf(Event core) => core switch
    {
        MouseEvent => "MouseEvent",
        KeyboardEvent => "KeyboardEvent",
        FocusEvent => "FocusEvent",
        UIEvent => "UIEvent",
        CustomEvent => "CustomEvent",
        ToggleEvent => "ToggleEvent",
        _ => "Event",
    };

    // The script object of an event, made when it is first asked for: an event of the DOM that no script made (a click's input and change) gets the members of its interface.
    internal EventObject WrapEvent(Event core)
    {
        if (_eventObjects.TryGetValue(core, out var existing))
            return existing;

        var name = InterfaceOf(core);
        var ev = new EventObject(Engine, _eventPrototypes[name], core);
        _eventObjects.Add(core, ev);
        if (name != "Event")
            ApplyEventMembers(ev, name, null);

        if (core is ToggleEvent toggle)
        {
            ev.FastSetProperty("oldState", new PropertyDescriptor(Js.Str(toggle.OldState), PropertyFlag.ConfigurableEnumerableWritable));
            ev.FastSetProperty("newState", new PropertyDescriptor(Js.Str(toggle.NewState), PropertyFlag.ConfigurableEnumerableWritable));
            ev.FastSetProperty("source", new PropertyDescriptor(Expose(TargetOf(toggle.Source)), PropertyFlag.ConfigurableEnumerableWritable));
        }

        return ev;
    }

    // The DOM event a script's constructor makes: the interfaces the DOM has give those, the others a plain event with their members as properties of the script object.
    private EventObject MakeEventObject(ObjectInstance prototype, string interfaceName, string type, EventInit init, ObjectInstance? members)
    {
        EventTarget? Related() =>
            members?.Get("relatedTarget") is { } value && value.IsObject() && (value is TargetObject || ReferenceEquals(value, Engine.Global)) ? Target(value).Core : null;

        Event core = interfaceName switch
        {
            "MouseEvent" or "PointerEvent" or "WheelEvent" or "DragEvent" => new MouseEvent(type, init, Related()),
            "FocusEvent" => new FocusEvent(type, init, Related()),
            "KeyboardEvent" => new KeyboardEvent(type, init),
            "UIEvent" or "InputEvent" or "TouchEvent" or "CompositionEvent" or "TextEvent" => new UIEvent(type, init),
            "CustomEvent" => new CustomEvent(type, null, init),
            "ToggleEvent" => new ToggleEvent(
                type,
                init,
                members?.Get("oldState") is { } oldState && !oldState.IsUndefined() ? Js.AsText(oldState) : string.Empty,
                members?.Get("newState") is { } newState && !newState.IsUndefined() ? Js.AsText(newState) : string.Empty,
                members?.Get("source") is NodeObject { Node: PeachBrackets.Dom.Element sourceElement } ? sourceElement : null),
            _ => new Event(type, init),
        };
        core.TimeStamp = NowMs;
        var ev = new EventObject(Engine, prototype, core);
        _eventObjects.Add(core, ev);
        return ev;
    }

    /// <summary>Sends an event along its path: the capturing listeners from the outside in, the target's, and the bubbling ones from the inside out.</summary>
    /// <returns>false when a listener cancelled it</returns>
    public bool DispatchEvent(TargetObject target, EventObject ev)
    {
        _recentEvents.Enqueue(ev.EventType + "@" + DescribeTarget(target));
        while (_recentEvents.Count > 8)
            _recentEvents.Dequeue();

        try
        {
            return ev.Trusted ? target.Core.DispatchTrustedEvent(ev.Core) : target.Core.DispatchEvent(ev.Core);
        }
        catch (DomException error)
        {
            throw DomError(error.Name, error.Message);
        }
        finally
        {
            SyncRelatedTarget(ev);
        }
    }

    /// <summary>Runs a listener of a script for an event of the DOM.</summary>
    internal void InvokeListener(JsValue callback, Event core)
    {
        var ev = WrapEvent(core);
        SyncRelatedTarget(ev);
        var current = Expose(TargetOf(core.CurrentTarget));
        if (Js.IsCallable(callback))
        {
            Call(callback, current, ev);
        }
        else if (callback.IsObject() && callback.AsObject().Get("handleEvent") is var handle && Js.IsCallable(handle))
        {
            Call(handle, callback, ev);
        }
    }

    /// <summary>Runs an <c>on&lt;type&gt;</c> handler: a function that returns false cancels a cancelable event (except an error).</summary>
    internal void InvokeHandler(JsValue handler, Event core)
    {
        var ev = WrapEvent(core);
        SyncRelatedTarget(ev);
        var result = Call(handler, Expose(TargetOf(core.CurrentTarget)), ev);
        if (result is { } value && value.IsBoolean() && !value.AsBoolean() && core.Cancelable && core.Type != "error")
            core.PreventDefault();
    }

    private JsValue? HandlerFor(TargetObject target, string type)
    {
        if (target.Handlers.TryGetValue(type, out var assigned))
            return assigned;

        // A handler written as an attribute, compiled the first time it is needed. The window's own come from the body's attributes.
        var element = target switch
        {
            NodeObject node when node.Node is DomElement => node,
            WindowObject when BodyForwarded.Contains(type) && Document.Body is { } body => Wrap(body),
            _ => null,
        };

        if (element is null || element.Node.GetAttribute("on" + type) is not { Length: > 0 } code)
            return null;

        if (element.AttributeHandlers.TryGetValue(type, out var cached) && cached.Code == code)
            return cached.Function;

        try
        {
            var function = Engine.Evaluate("(function(event){" + code + "\n})");
            element.AttributeHandlers[type] = (code, function);
            return function;
        }
        catch (Exception error) when (IsScriptFailure(error))
        {
            ReportError(error);
            return null;
        }
    }
}

/// <summary>A listener a script added: its function, or its object with a <c>handleEvent</c>.</summary>
internal sealed class JsEventListener(ScriptRuntime runtime, JsValue callback) : EventListener
{
    public JsValue Callback { get; } = callback;

    public override void HandleEvent(Event e) => runtime.InvokeListener(Callback, e);

    // The same callback is the same listener, for adding it twice and for taking it out.
    public override bool Equals(object? obj) =>
        obj is JsEventListener other && (Callback.IsObject() && other.Callback.IsObject() ? ReferenceEquals(Callback.AsObject(), other.Callback.AsObject()) : Callback.Equals(other.Callback));

    public override int GetHashCode() => Callback.IsObject() ? System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(Callback.AsObject()) : Callback.GetHashCode();
}

/// <summary>An <c>on&lt;type&gt;</c> handler of a script (assigned, or compiled from an attribute).</summary>
internal sealed class JsHandlerListener(ScriptRuntime runtime, JsValue handler) : EventListener
{
    public override void HandleEvent(Event e) => runtime.InvokeHandler(handler, e);
}

/// <summary>The signal of a script (<c>AbortSignal</c>) as the DOM's listener options take it.</summary>
internal sealed class JsAbortSignal(ScriptRuntime runtime, ObjectInstance signal) : IAbortSignalSource
{
    public bool Aborted => Jint.Runtime.TypeConverter.ToBoolean(signal.Get("aborted"));

    public IDisposable Subscribe(Action onAbort)
    {
        var removal = Js.Function(runtime.Engine, "removeListener", 0, (_, _) =>
        {
            onAbort();
            return JsValue.Undefined;
        });
        signal.Get("addEventListener").Call(signal, [Js.Str("abort"), removal]);
        return new Unsubscribed();
    }

    private sealed class Unsubscribed : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
