using System;

namespace PeachBrackets.Dom;

/// <summary>An event of the user interface (the standard's <c>UIEvent</c>).</summary>
public class UIEvent : Event
{
    /// <summary>Makes a user interface event.</summary>
    /// <param name="type">the type of event</param>
    /// <param name="init">the options of the event</param>
    /// <param name="detail">a number the type gives a meaning (the click count of a click)</param>
    public UIEvent(string type, EventInit init = default, int detail = 0) : base(type, init) => Detail = detail;

    internal UIEvent()
    {
    }

    /// <summary>A number the type gives a meaning.</summary>
    public int Detail { get; }
}

/// <summary>The modifier keys held while an input event happened.</summary>
[Flags]
public enum KeyModifiers
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>Control.</summary>
    Control = 1,

    /// <summary>Shift.</summary>
    Shift = 2,

    /// <summary>Alt (Option).</summary>
    Alt = 4,

    /// <summary>The meta key (Windows, Command).</summary>
    Meta = 8,
}

/// <summary>An event of a mouse or another pointer (the standard's <c>MouseEvent</c>); a click of it activates the element it is at.</summary>
public class MouseEvent : UIEvent
{
    /// <summary>Makes a mouse event.</summary>
    /// <param name="type">the type of event (<c>click</c>, <c>mousedown</c>...)</param>
    /// <param name="init">the options of the event</param>
    /// <param name="relatedTarget">the other target the event concerns (the element the pointer came from or goes to)</param>
    public MouseEvent(string type, EventInit init = default, EventTarget? relatedTarget = null) : base(type, init) => RelatedTarget = relatedTarget;

    internal MouseEvent()
    {
    }

    /// <summary>Where the pointer was in the viewport.</summary>
    public (double X, double Y) Client { get; init; }

    /// <summary>The button that changed (0 the main one).</summary>
    public int Button { get; init; }

    /// <summary>The buttons held, as bits.</summary>
    public int Buttons { get; init; }

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers { get; init; }

    /// <summary>The other target the event concerns (the element the pointer came from or goes to), as the current target sees it; null for the targets that may not see it.</summary>
    public EventTarget? RelatedTarget { get; private set; }

    internal override EventTarget? RelatedTargetSlot { get => RelatedTarget; set => RelatedTarget = value; }

    internal override bool IsActivationEvent => Type == "click";
}

/// <summary>An event of the keyboard (the standard's <c>KeyboardEvent</c>).</summary>
public class KeyboardEvent : UIEvent
{
    /// <summary>Makes a keyboard event.</summary>
    /// <param name="type">the type of event (<c>keydown</c>, <c>keyup</c>)</param>
    /// <param name="init">the options of the event</param>
    public KeyboardEvent(string type, EventInit init = default) : base(type, init)
    {
    }

    internal KeyboardEvent()
    {
    }

    /// <summary>The value of the key (<c>a</c>, <c>Enter</c>).</summary>
    public string Key { get; init; } = string.Empty;

    /// <summary>The physical key (<c>KeyA</c>, <c>Enter</c>).</summary>
    public string Code { get; init; } = string.Empty;

    /// <summary>The modifier keys held.</summary>
    public KeyModifiers Modifiers { get; init; }

    /// <summary>Whether the key is held down and repeating.</summary>
    public bool Repeat { get; init; }
}

/// <summary>An event of a target taking or losing the focus (the standard's <c>FocusEvent</c>).</summary>
public class FocusEvent : UIEvent
{
    /// <summary>Makes a focus event.</summary>
    /// <param name="type">the type of event (<c>focus</c>, <c>blur</c>, <c>focusin</c>, <c>focusout</c>)</param>
    /// <param name="init">the options of the event</param>
    /// <param name="relatedTarget">the target that lost the focus (for focus) or takes it (for blur)</param>
    public FocusEvent(string type, EventInit init = default, EventTarget? relatedTarget = null) : base(type, init) => RelatedTarget = relatedTarget;

    internal FocusEvent()
    {
    }

    /// <summary>The target that lost the focus (for focus) or takes it (for blur), as the current target sees it; null for the targets that may not see it.</summary>
    public EventTarget? RelatedTarget { get; private set; }

    internal override EventTarget? RelatedTargetSlot { get => RelatedTarget; set => RelatedTarget = value; }
}
