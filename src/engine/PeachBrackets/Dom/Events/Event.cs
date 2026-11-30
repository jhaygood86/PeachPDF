using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace PeachBrackets.Dom;

/// <summary>Where an event is in its dispatch (the standard's <c>eventPhase</c>).</summary>
public enum EventPhase
{
    /// <summary>The event is not being dispatched.</summary>
    None = 0,

    /// <summary>The event is going down the path to its target.</summary>
    Capturing = 1,

    /// <summary>The event is at its target (or at a shadow host that is the target as the outside sees it).</summary>
    AtTarget = 2,

    /// <summary>The event is coming back up the path.</summary>
    Bubbling = 3,
}

/// <summary>The options an <see cref="Event"/> is made with (the standard's <c>EventInit</c>).</summary>
public readonly record struct EventInit
{
    /// <summary>Whether the event goes back up the path after the target.</summary>
    public bool Bubbles { get; init; }

    /// <summary>Whether <see cref="Event.PreventDefault"/> has an effect.</summary>
    public bool Cancelable { get; init; }

    /// <summary>Whether the event crosses the boundary of a shadow tree to its host.</summary>
    public bool Composed { get; init; }
}

/// <summary>
/// An event (the DOM Standard's <c>Event</c>): something that happened to a target, which is sent along a path of targets to the listeners on them by
/// <see cref="EventTarget.DispatchEvent(Event)"/>. The event holds what the dispatch needs and answers what a listener asks.
/// </summary>
public class Event
{
    /// <summary>Where the time stamps of events come from, in milliseconds. A host with a clock of its own (the script host's virtual clock) sets <see cref="TimeStamp"/> itself.</summary>
    public static Func<double> Clock { get; set; } = static () => Stopwatch.GetTimestamp() * 1000.0 / Stopwatch.Frequency;

    private bool _canceled;

    /// <summary>Makes an event.</summary>
    /// <param name="type">what kind of event it is (<c>click</c>, <c>load</c>...)</param>
    /// <param name="init">the options of the event</param>
    public Event(string type, EventInit init = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        Type = type;
        Bubbles = init.Bubbles;
        Cancelable = init.Cancelable;
        Composed = init.Composed;
        TimeStamp = Clock();
        Initialized = true;
    }

    /// <summary>An event that has not been initialized (the legacy <c>document.createEvent</c>): it cannot be dispatched until <see cref="InitEvent"/> gives it a type.</summary>
    internal Event()
    {
        Type = string.Empty;
        TimeStamp = Clock();
    }

    /// <summary>The kind of event.</summary>
    public string Type { get; private set; }

    /// <summary>Whether the event goes back up the path after the target.</summary>
    public bool Bubbles { get; private set; }

    /// <summary>Whether <see cref="PreventDefault"/> has an effect.</summary>
    public bool Cancelable { get; private set; }

    /// <summary>Whether the event crosses the boundary of a shadow tree to its host.</summary>
    public bool Composed { get; private set; }

    /// <summary>The target the event was dispatched at, as the target now being invoked sees it (a node inside a shadow tree is seen from outside as its host).</summary>
    public EventTarget? Target { get; internal set; }

    /// <summary>The target whose listeners are being run, or null when no dispatch is going on.</summary>
    public EventTarget? CurrentTarget { get; internal set; }

    /// <summary>Where the event is in its dispatch.</summary>
    public EventPhase Phase { get; internal set; }

    /// <summary>Whether the event is being dispatched now.</summary>
    public bool IsDispatching => Dispatching;

    /// <summary>The legacy <c>cancelBubble</c>: whether propagation was stopped; setting it to true stops it.</summary>
    public bool CancelBubble
    {
        get => StopPropagationFlag;
        set
        {
            if (value)
            {
                StopPropagation();
            }
        }
    }

    /// <summary>The legacy <c>returnValue</c>: false once the default was prevented; setting it to false prevents it.</summary>
    public bool ReturnValue
    {
        get => !_canceled;
        set
        {
            if (!value)
            {
                PreventDefault();
            }
        }
    }

    /// <summary>Whether <see cref="PreventDefault"/> has been called on a cancelable event outside a passive listener.</summary>
    public bool DefaultPrevented => _canceled;

    /// <summary>Whether the user agent made the event (a key press, a load) and not code that created it.</summary>
    public bool IsTrusted { get; internal set; }

    /// <summary>When the event was made, in milliseconds on <see cref="Clock"/> (or the clock of the host that set it).</summary>
    public double TimeStamp { get; set; }

    /// <summary>The other target an event concerns (the element the pointer came from, the one that took the focus), retargeted for each target the event is invoked on; null for most events.</summary>
    internal virtual EventTarget? RelatedTargetSlot { get => null; set { } }

    internal bool Initialized { get; set; }

    internal bool Dispatching { get; set; }

    internal bool StopPropagationFlag { get; set; }

    internal bool StopImmediatePropagationFlag { get; set; }

    internal bool InPassiveListener { get; set; }

    /// <summary>What the legacy pre-activation behavior of the target kept for the activation behavior or its undoing (a checkbox's checkedness before the click).</summary>
    internal object? ActivationState { get; set; }

    internal List<EventPathItem> Path { get; set; } = [];

    /// <summary>Whether the event is one a click activates (a click of a mouse); the dispatch looks for an element with an activation behavior.</summary>
    internal virtual bool IsActivationEvent => false;

    /// <summary>Gives an event its type and options again (the legacy <c>initEvent</c>, which an event from <see cref="Document.CreateEvent(string)"/> needs); it does nothing while the event is dispatched.</summary>
    /// <param name="type">the type of event</param>
    /// <param name="bubbles">whether the event goes back up the path</param>
    /// <param name="cancelable">whether the default action can be prevented</param>
    public void InitEvent(string type, bool bubbles = false, bool cancelable = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        Init(type, bubbles, cancelable);
    }

    internal void Init(string type, bool bubbles, bool cancelable)
    {
        if (Dispatching)
        {
            return;
        }

        Initialized = true;
        StopPropagationFlag = false;
        StopImmediatePropagationFlag = false;
        _canceled = false;
        Target = null;
        Type = type;
        Bubbles = bubbles;
        Cancelable = cancelable;
        TimeStamp = Clock();
    }

    /// <summary>Cancels the event's default action, when it is cancelable and no passive listener is running.</summary>
    public void PreventDefault()
    {
        if (Cancelable && !InPassiveListener)
        {
            _canceled = true;
        }
    }

    /// <summary>Keeps the event from going on to the targets after the current one.</summary>
    public void StopPropagation() => StopPropagationFlag = true;

    /// <summary>Keeps the event from going on to the other listeners of the current target and to the targets after it.</summary>
    public void StopImmediatePropagation()
    {
        StopPropagationFlag = true;
        StopImmediatePropagationFlag = true;
    }

    /// <summary>
    /// The targets the event is going through, outermost last, as the current target sees them: what a closed shadow tree holds is left out of the path seen from outside it
    /// (the standard's <c>composedPath</c>). Empty when no dispatch is going on.
    /// </summary>
    public IReadOnlyList<EventTarget> ComposedPath()
    {
        var path = Path;
        if (path.Count == 0 || CurrentTarget is not { } currentTarget)
        {
            return [];
        }

        var composed = new List<EventTarget> { currentTarget };
        var currentTargetIndex = 0;
        var currentTargetHiddenSubtreeLevel = 0;
        for (var index = path.Count - 1; index >= 0; index--)
        {
            if (path[index].RootOfClosedTree)
            {
                currentTargetHiddenSubtreeLevel++;
            }

            if (ReferenceEquals(path[index].InvocationTarget, currentTarget))
            {
                currentTargetIndex = index;
                break;
            }

            if (path[index].SlotInClosedTree)
            {
                currentTargetHiddenSubtreeLevel--;
            }
        }

        var currentHiddenLevel = currentTargetHiddenSubtreeLevel;
        var maxHiddenLevel = currentTargetHiddenSubtreeLevel;
        for (var index = currentTargetIndex - 1; index >= 0; index--)
        {
            if (path[index].RootOfClosedTree)
            {
                currentHiddenLevel++;
            }

            if (currentHiddenLevel <= maxHiddenLevel)
            {
                composed.Insert(0, path[index].InvocationTarget);
            }

            if (path[index].SlotInClosedTree)
            {
                currentHiddenLevel--;
                if (currentHiddenLevel < maxHiddenLevel)
                {
                    maxHiddenLevel = currentHiddenLevel;
                }
            }
        }

        currentHiddenLevel = currentTargetHiddenSubtreeLevel;
        maxHiddenLevel = currentTargetHiddenSubtreeLevel;
        for (var index = currentTargetIndex + 1; index < path.Count; index++)
        {
            if (path[index].SlotInClosedTree)
            {
                currentHiddenLevel++;
            }

            if (currentHiddenLevel <= maxHiddenLevel)
            {
                composed.Add(path[index].InvocationTarget);
            }

            if (path[index].RootOfClosedTree)
            {
                currentHiddenLevel--;
                if (currentHiddenLevel < maxHiddenLevel)
                {
                    maxHiddenLevel = currentHiddenLevel;
                }
            }
        }

        return composed;
    }
}

/// <summary>One stop on the path of an event (the standard's event path struct).</summary>
internal sealed class EventPathItem(EventTarget invocationTarget, EventTarget? shadowAdjustedTarget, EventTarget? relatedTarget, bool slotInClosedTree)
{
    internal EventTarget InvocationTarget { get; } = invocationTarget;

    internal EventTarget? ShadowAdjustedTarget { get; } = shadowAdjustedTarget;

    internal EventTarget? RelatedTarget { get; } = relatedTarget;

    internal bool SlotInClosedTree { get; } = slotInClosedTree;

    internal bool RootOfClosedTree { get; } = invocationTarget is ShadowRoot { Mode: ShadowRootMode.Closed };
}

/// <summary>An event that carries a value of the sender's (the standard's <c>CustomEvent</c>).</summary>
public class CustomEvent : Event
{
    /// <summary>Makes an event with a value.</summary>
    /// <param name="type">what kind of event it is</param>
    /// <param name="detail">what the sender wants the listeners to have</param>
    /// <param name="init">the options of the event</param>
    public CustomEvent(string type, object? detail = null, EventInit init = default) : base(type, init) => Detail = detail;

    internal CustomEvent()
    {
    }

    /// <summary>What the sender gave the event.</summary>
    public object? Detail { get; }
}
