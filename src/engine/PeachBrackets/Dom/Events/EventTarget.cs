using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>What runs when an event reaches a target (the standard's event listener callback).</summary>
public abstract class EventListener
{
    /// <summary>Runs the listener.</summary>
    /// <param name="e">the event</param>
    public abstract void HandleEvent(Event e);

    /// <summary>Makes a listener of a delegate. Two listeners made of the same delegate are one listener to <see cref="EventTarget.AddEventListener(string, EventListener, AddEventListenerOptions)"/> and to removal.</summary>
    /// <param name="handler">what to run</param>
    public static EventListener From(Action<Event> handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        return new DelegateEventListener(handler);
    }

    private sealed class DelegateEventListener(Action<Event> handler) : EventListener
    {
        public override void HandleEvent(Event e) => handler(e);

        public override bool Equals(object? obj) => obj is DelegateEventListener other && other.Handler.Equals(handler);

        public override int GetHashCode() => handler.GetHashCode();

        private Action<Event> Handler => handler;
    }
}

/// <summary>Something an <see cref="AddEventListenerOptions.Signal"/> can be: it says whether it has been aborted and calls back when it is.</summary>
public interface IAbortSignalSource
{
    /// <summary>Whether it has been aborted.</summary>
    bool Aborted { get; }

    /// <summary>Calls <paramref name="onAbort"/> when it is aborted (at once if it is).</summary>
    /// <param name="onAbort">what to do</param>
    /// <returns>what to dispose to stop waiting</returns>
    IDisposable Subscribe(Action onAbort);
}

/// <summary>The options of <see cref="EventTarget.AddEventListener(string, EventListener, AddEventListenerOptions)"/> (the standard's <c>AddEventListenerOptions</c>).</summary>
public readonly record struct AddEventListenerOptions
{
    /// <summary>Whether the listener runs on the way down to the target, not the way back up.</summary>
    public bool Capture { get; init; }

    /// <summary>Whether the listener is taken out the first time it runs.</summary>
    public bool Once { get; init; }

    /// <summary>Whether <see cref="Event.PreventDefault"/> does nothing in the listener; null for the target's default (true for scroll-blocking events on the window, the document, its element and body).</summary>
    public bool? Passive { get; init; }

    /// <summary>A signal whose abort takes the listener out.</summary>
    public IAbortSignalSource? Signal { get; init; }
}

internal sealed class ListenerEntry(EventListener callback, bool capture, bool once, bool passive)
{
    internal EventListener Callback { get; } = callback;

    internal bool Capture { get; } = capture;

    internal bool Once { get; } = once;

    internal bool Passive { get; } = passive;

    internal bool Removed { get; set; }

    internal IDisposable? SignalSubscription { get; set; }
}

/// <summary>
/// Something events are sent to (the DOM Standard's <c>EventTarget</c>): listeners are added for a type of event, and <see cref="DispatchEvent(Event)"/> sends an event along the
/// path of its target (for a node: its ancestors, through slots and out of shadow trees by the event's <see cref="Event.Composed"/> flag) to the listeners that want it.
/// </summary>
public class EventTarget
{
    // Listeners by type: a copy-on-write array per type, so a dispatch reads one and a listener added or removed during it cannot change what that dispatch runs. Made on the first
    // listener, so a target nothing listens to holds one null reference.
    private Dictionary<string, ListenerEntry[]>? _listeners;

    /// <summary>Makes an event target.</summary>
    public EventTarget()
    {
    }

    /// <summary>What a host keeps for this target (the script host's one object for it), so it need not look it up by target.</summary>
    internal object? Handle { get; set; }

    /// <summary>Adds a listener for a type of event; a listener already added with the same callback and capture flag is not added again.</summary>
    /// <param name="type">the type of event</param>
    /// <param name="callback">what to run, or null to add nothing</param>
    /// <param name="options">when and how it runs</param>
    public void AddEventListener(string type, EventListener? callback, AddEventListenerOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (callback is null || options.Signal is { Aborted: true })
        {
            return;
        }

        _listeners ??= new Dictionary<string, ListenerEntry[]>(StringComparer.Ordinal);
        _listeners.TryGetValue(type, out var current);
        current ??= [];
        foreach (var existing in current)
        {
            if (!existing.Removed && existing.Capture == options.Capture && existing.Callback.Equals(callback))
            {
                return;
            }
        }

        var passive = options.Passive ?? (type is "touchstart" or "touchmove" or "wheel" or "mousewheel" && IsDefaultPassiveTarget);
        var added = new ListenerEntry(callback, options.Capture, options.Once, passive);
        _listeners[type] = [.. current, added];
        if (options.Signal is { } signal)
        {
            added.SignalSubscription = signal.Subscribe(() => RemoveEntry(type, added));
        }
    }

    /// <summary>Adds a listener for a type of event.</summary>
    /// <param name="type">the type of event</param>
    /// <param name="handler">what to run</param>
    /// <param name="capture">whether it runs on the way down to the target</param>
    public void AddEventListener(string type, Action<Event> handler, bool capture = false) =>
        AddEventListener(type, EventListener.From(handler), new AddEventListenerOptions { Capture = capture });

    /// <summary>Takes out the listener added with this callback and capture flag, if there is one.</summary>
    /// <param name="type">the type of event</param>
    /// <param name="callback">what was added</param>
    /// <param name="capture">the capture flag it was added with</param>
    public void RemoveEventListener(string type, EventListener? callback, bool capture = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (callback is null || _listeners is null || !_listeners.TryGetValue(type, out var current))
        {
            return;
        }

        foreach (var entry in current)
        {
            if (!entry.Removed && entry.Capture == capture && entry.Callback.Equals(callback))
            {
                RemoveEntry(type, entry);
                return;
            }
        }
    }

    /// <summary>Takes out the listener added with this delegate and capture flag, if there is one.</summary>
    /// <param name="type">the type of event</param>
    /// <param name="handler">what was added</param>
    /// <param name="capture">the capture flag it was added with</param>
    public void RemoveEventListener(string type, Action<Event> handler, bool capture = false) => RemoveEventListener(type, EventListener.From(handler), capture);

    private void RemoveEntry(string type, ListenerEntry entry)
    {
        entry.Removed = true;
        entry.SignalSubscription?.Dispose();
        if (_listeners is not null && _listeners.TryGetValue(type, out var current))
        {
            var kept = current.Where(each => !ReferenceEquals(each, entry)).ToArray();
            if (kept.Length == 0)
            {
                _listeners.Remove(type);
            }
            else
            {
                _listeners[type] = kept;
            }
        }
    }

    /// <summary>Whether any listener is added for the type.</summary>
    /// <param name="type">the type of event</param>
    public bool HasEventListeners(string type) => _listeners is not null && _listeners.ContainsKey(type);

    /// <summary>Whether this target runs scroll-blocking listeners as passive unless told otherwise.</summary>
    internal virtual bool IsDefaultPassiveTarget => false;

    /// <summary>The target the event goes to after this one (the standard's "get the parent"); null ends the path.</summary>
    internal virtual EventTarget? GetTheParent(Event e) => null;

    /// <summary>Whether this target does something when it is clicked (follows a link, toggles a checkbox).</summary>
    internal virtual bool HasActivationBehavior => false;

    /// <summary>What a target with an activation behavior does before the event's listeners run, for the legacy behaviors that change state the listeners can see (a checkbox's checkedness).</summary>
    internal virtual void LegacyPreActivationBehavior(Event e)
    {
    }

    /// <summary>What a target does when it is clicked and the click was not canceled.</summary>
    internal virtual void ActivationBehavior(Event e)
    {
    }

    /// <summary>What a target does to undo its legacy pre-activation behavior when the click was canceled.</summary>
    internal virtual void LegacyCanceledActivationBehavior(Event e)
    {
    }

    /// <summary>Where an exception that a listener threw is reported; the dispatch goes on to the next listener.</summary>
    internal virtual void ReportListenerException(Exception exception, Event e) =>
        System.Diagnostics.Trace.TraceError($"A listener of '{e.Type}' threw: {exception}");

    /// <summary>Sends the event along the path of this target to the listeners that want it, and says whether the event was not canceled.</summary>
    /// <param name="e">the event, not being dispatched already</param>
    /// <returns>false when a listener canceled a cancelable event</returns>
    /// <exception cref="DomException">the event is being dispatched or was never initialized (<see cref="DomException.InvalidStateError"/>)</exception>
    public bool DispatchEvent(Event e)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.Dispatching || !e.Initialized)
        {
            throw new DomException(DomException.InvalidStateError, "The event is already being dispatched or was never initialized.");
        }

        return Dispatch(e);
    }

    /// <summary>
    /// Dispatches an event the user agent made and not page code (<see cref="Event.IsTrusted"/>): a key press or a click the host of the document passes in. Page code can only dispatch
    /// untrusted events, with <see cref="DispatchEvent(Event)"/>.
    /// </summary>
    /// <param name="e">the event, not being dispatched already</param>
    /// <returns>false when a listener canceled a cancelable event</returns>
    public bool DispatchTrustedEvent(Event e)
    {
        ArgumentNullException.ThrowIfNull(e);
        e.IsTrusted = true;
        return DispatchEvent(e);
    }

    /// <summary>
    /// Where the handlers of this target come from that are not added as listeners (the <c>on&lt;type&gt;</c> properties and attributes), by type of event, or null for none. A handler
    /// runs after the listeners of its target, once, as a listener that is not capturing. A node or a window asks the resolver of its document
    /// (<see cref="Document.EventHandlerResolver"/>) instead.
    /// </summary>
    public Func<string, EventListener?>? HandlerResolver { get; set; }

    /// <summary>The handler this target has for the type of event, or null.</summary>
    internal virtual EventListener? ResolveHandler(string type) => HandlerResolver?.Invoke(type);

    // The standard's "dispatch" (DOM Standard 2.9).
    private bool Dispatch(Event e)
    {
        e.Dispatching = true;
        var target = (EventTarget)this;
        EventTarget? activationTarget = null;
        var relatedTarget = Retarget(e.RelatedTargetSlot, target);
        var clearTargets = false;
        e.Target = this;
        e.Path = [];
        try
        {
            if (!ReferenceEquals(target, relatedTarget) || ReferenceEquals(target, e.RelatedTargetSlot))
            {
                e.Path.Add(new EventPathItem(target, target, relatedTarget, slotInClosedTree: false));
                var isActivationEvent = e.IsActivationEvent;
                if (isActivationEvent && target.HasActivationBehavior)
                {
                    activationTarget = target;
                }

                Element? slottable = target is Node targetNode ? AssignedSlotItem(targetNode) : null;
                var slotInClosedTree = false;
                var parent = target.GetTheParent(e);
                while (parent is not null && e.Path.Count < 10_000)
                {
                    if (slottable is not null)
                    {
                        slottable = null;
                        if (parent is Element { } slotElement && slotElement.GetRootNode() is ShadowRoot { Mode: ShadowRootMode.Closed })
                        {
                            slotInClosedTree = true;
                        }
                    }

                    if (parent is Node parentNode && AssignedSlotItem(parentNode) is { } parentSlot)
                    {
                        slottable = parentSlot;
                    }

                    relatedTarget = Retarget(e.RelatedTargetSlot, parent);
                    if (parent is Window || (parent is Node node && target is Node targetNodeNow && IsShadowIncludingInclusiveAncestor(targetNodeNow.GetRootNode(), node)))
                    {
                        if (isActivationEvent && e.Bubbles && activationTarget is null && parent.HasActivationBehavior)
                        {
                            activationTarget = parent;
                        }

                        e.Path.Add(new EventPathItem(parent, null, relatedTarget, slotInClosedTree));
                    }
                    else if (ReferenceEquals(parent, relatedTarget))
                    {
                        parent = null;
                    }
                    else
                    {
                        target = parent;
                        if (isActivationEvent && activationTarget is null && target.HasActivationBehavior)
                        {
                            activationTarget = target;
                        }

                        e.Path.Add(new EventPathItem(parent, target, relatedTarget, slotInClosedTree));
                    }

                    if (parent is not null)
                    {
                        parent = parent.GetTheParent(e);
                    }

                    slotInClosedTree = false;
                }

                var clearTargetsItem = e.Path.LastOrDefault(item => item.ShadowAdjustedTarget is not null) ?? e.Path[0];
                clearTargets = (clearTargetsItem.ShadowAdjustedTarget is Node adjusted && adjusted.GetRootNode() is ShadowRoot)
                    || (clearTargetsItem.RelatedTarget is Node related && related.GetRootNode() is ShadowRoot);

                activationTarget?.LegacyPreActivationBehavior(e);

                for (var index = e.Path.Count - 1; index >= 0; index--)
                {
                    e.Phase = e.Path[index].ShadowAdjustedTarget is not null ? EventPhase.AtTarget : EventPhase.Capturing;
                    Invoke(e.Path[index], e, capturing: true);
                }

                for (var index = 0; index < e.Path.Count; index++)
                {
                    if (e.Path[index].ShadowAdjustedTarget is not null)
                    {
                        e.Phase = EventPhase.AtTarget;
                    }
                    else
                    {
                        if (!e.Bubbles)
                        {
                            continue;
                        }

                        e.Phase = EventPhase.Bubbling;
                    }

                    Invoke(e.Path[index], e, capturing: false);
                }
            }

            e.Phase = EventPhase.None;
            e.CurrentTarget = null;
            e.Path = [];
            e.Dispatching = false;
            e.StopPropagationFlag = false;
            e.StopImmediatePropagationFlag = false;
            if (clearTargets)
            {
                e.Target = null;
                e.RelatedTargetSlot = null;
            }

            if (activationTarget is not null)
            {
                if (!e.DefaultPrevented)
                {
                    activationTarget.ActivationBehavior(e);
                }
                else
                {
                    activationTarget.LegacyCanceledActivationBehavior(e);
                }
            }
        }
        finally
        {
            e.Dispatching = false;
            e.Phase = EventPhase.None;
            e.CurrentTarget = null;
        }

        return !e.DefaultPrevented;
    }

    // The standard's "inner invoke" over the targets of one path item.
    private static void Invoke(EventPathItem item, Event e, bool capturing)
    {
        // The event's target is the shadow-adjusted target of the last item at or before this one that has one.
        for (var index = e.Path.IndexOf(item); index >= 0; index--)
        {
            if (e.Path[index].ShadowAdjustedTarget is { } adjusted)
            {
                e.Target = adjusted;
                break;
            }
        }

        e.RelatedTargetSlot = item.RelatedTarget;
        if (e.StopPropagationFlag)
        {
            return;
        }

        e.CurrentTarget = item.InvocationTarget;
        var target = item.InvocationTarget;
        if (target._listeners is not null && target._listeners.TryGetValue(e.Type, out var listeners))
        {
            foreach (var entry in listeners)
            {
                if (e.StopImmediatePropagationFlag)
                {
                    return;
                }

                if (entry.Removed || (capturing && !entry.Capture) || (!capturing && entry.Capture))
                {
                    continue;
                }

                if (entry.Once)
                {
                    target.RemoveEntry(e.Type, entry);
                }

                Run(target, entry.Callback, e, entry.Passive);
            }
        }

        // The handler (the on<type> property or attribute) runs after the listeners of the target, and only on the way back up.
        if (!capturing && !e.StopImmediatePropagationFlag && target.ResolveHandler(e.Type) is { } handler)
        {
            Run(target, handler, e, passive: false);
        }
    }

    private static void Run(EventTarget target, EventListener callback, Event e, bool passive)
    {
        e.InPassiveListener = passive;
        try
        {
            callback.HandleEvent(e);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            target.ReportListenerException(exception, e);
        }
        finally
        {
            e.InPassiveListener = false;
        }
    }

    // The slot a node a host has as a child is assigned to, whatever the root's mode: the next stop of the event after the node.
    private static Element? AssignedSlotItem(Node node) => SlotAlgorithms.AssignedSlotAnyMode(node);

    /// <summary>The standard's "retarget": what the target looks like from the other, which is its shadow host when it is inside a shadow tree the other is not in.</summary>
    internal static EventTarget? Retarget(EventTarget? a, EventTarget? b)
    {
        while (true)
        {
            if (a is not Node aNode || b is null)
            {
                return a;
            }

            var root = aNode.GetRootNode();
            if (root is not ShadowRoot shadow)
            {
                return a;
            }

            if (b is Node bNode && IsShadowIncludingInclusiveAncestor(root, bNode))
            {
                return a;
            }

            a = shadow.Host;
        }
    }

    // Whether the node is the other node or holds it, going from a shadow root to its host.
    internal static bool IsShadowIncludingInclusiveAncestor(Node ancestor, Node node)
    {
        for (Node? current = node; current is not null;)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = current.ParentNode ?? (current as ShadowRoot)?.Host;
        }

        return false;
    }
}

/// <summary>
/// The window of a document in a browsing context: the last target of an event that goes up from the document, and the one scripts of the page see as their global object. A
/// document that is not shown in a browsing context has no window (<see cref="Document.DefaultView"/> is null), and its events stop at it.
/// </summary>
public sealed class Window : EventTarget
{
    internal Window(Document document) => Document = document;

    internal override EventListener? ResolveHandler(string type) => Document.EventHandlerResolver?.Invoke(this, type) ?? base.ResolveHandler(type);

    /// <summary>The document the window shows.</summary>
    public Document Document { get; }

    internal override bool IsDefaultPassiveTarget => true;
}
