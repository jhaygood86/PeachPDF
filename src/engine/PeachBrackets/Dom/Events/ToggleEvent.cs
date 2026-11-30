namespace PeachBrackets.Dom;

/// <summary>An event of an element changing between two states (the standard's <c>ToggleEvent</c>): <c>beforetoggle</c> and <c>toggle</c> of a popover or a <c>details</c> element.</summary>
public class ToggleEvent : Event
{
    /// <summary>Makes a toggle event.</summary>
    /// <param name="type">the type of event (<c>beforetoggle</c>, <c>toggle</c>)</param>
    /// <param name="init">the options of the event</param>
    /// <param name="oldState">the state the element was in, <c>open</c> or <c>closed</c></param>
    /// <param name="newState">the state it goes to, <c>open</c> or <c>closed</c></param>
    /// <param name="source">the element that made the change (the button of a popover)</param>
    public ToggleEvent(string type, EventInit init = default, string oldState = "", string newState = "", Element? source = null) : base(type, init)
    {
        OldState = oldState ?? string.Empty;
        NewState = newState ?? string.Empty;
        Source = source;
    }

    internal ToggleEvent()
    {
    }

    /// <summary>The state the element was in, <c>open</c> or <c>closed</c>.</summary>
    public string OldState { get; } = string.Empty;

    /// <summary>The state the element goes to, <c>open</c> or <c>closed</c>.</summary>
    public string NewState { get; } = string.Empty;

    /// <summary>The element that made the change, or null.</summary>
    public Element? Source { get; }
}
