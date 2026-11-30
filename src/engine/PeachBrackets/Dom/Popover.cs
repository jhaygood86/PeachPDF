using System;
using System.Collections.Generic;

namespace PeachBrackets.Dom;

// The Popover API of the HTML standard: the popover attribute, showPopover, hidePopover and togglePopover with their validity checks and the beforetoggle and toggle events,
// the stacks of showing auto and hint popovers (showing one hides the ones it is not inside), invoker elements (popovertarget and popovertargetaction), and light dismiss
// (a press and release outside, the Escape key). The showing state is what :popover-open matches; nothing is drawn in a top layer.
public partial class Element
{
    private sealed class PopoverRecord
    {
        public bool Showing;
        public Element? Explicit;
        public PendingToggle? Pending;
    }

    private sealed class PendingToggle(string oldState)
    {
        public string OldState { get; } = oldState;

        public bool Cancelled { get; set; }
    }

    private PopoverRecord? _popover;

    private PopoverRecord PopoverState => _popover ??= new PopoverRecord();

    /// <summary>Whether the element is a popover that is showing (what <c>:popover-open</c> matches).</summary>
    public bool PopoverOpen => _popover is { Showing: true };

    private static string? PopoverTypeOf(string? value)
    {
        if (value is null)
        {
            return null;
        }

        value = Ascii.ToLower(value);
        return value is "" or "auto" ? "auto" : value == "hint" ? "hint" : "manual";
    }

    private string? PopoverType => IsHtmlElement ? PopoverTypeOf(GetAttribute("popover")) : null;

    /// <summary>The kind of popover the element is, from its <c>popover</c> attribute: <c>auto</c>, <c>hint</c> or <c>manual</c>, or null when it is not a popover (the standard's <c>popover</c>). Setting null takes the attribute off.</summary>
    public string? Popover
    {
        get => PopoverType;
        set
        {
            if (value is null)
            {
                RemoveAttribute("popover");
            }
            else
            {
                SetAttribute("popover", value);
            }
        }
    }

    // Whether the popover is in the state the call expects; throws for a call that can never work.
    private bool CheckPopoverValidity(bool expectedToBeShowing, bool throwExceptions)
    {
        if (PopoverType is null)
        {
            return throwExceptions
                ? throw new DomException(DomException.NotSupportedError, "Not supported on elements that do not have a valid value for the 'popover' attribute.")
                : false;
        }

        if (expectedToBeShowing != PopoverOpen)
        {
            return false;
        }

        if (!IsConnected)
        {
            return throwExceptions ? throw new DomException(DomException.InvalidStateError, "Invalid on disconnected popover elements.") : false;
        }

        if (Is("dialog") && IsModalDialog)
        {
            return throwExceptions ? throw new DomException(DomException.InvalidStateError, "The element is a modal dialog, which cannot be a popover.") : false;
        }

        return true;
    }

    private bool FireToggle(string type, string oldState, string newState, bool cancelable, Element? source) =>
        DispatchTrustedEvent(new ToggleEvent(type, new EventInit { Cancelable = cancelable }, oldState, newState, source));

    // The standard queues a task for the toggle event; one still waiting is replaced, and the new event reports the state the first one was to leave.
    private void QueueToggle(string oldState, string newState)
    {
        var record = PopoverState;
        if (record.Pending is { } previous)
        {
            oldState = previous.OldState;
            previous.Cancelled = true;
        }

        var pending = new PendingToggle(oldState);
        record.Pending = pending;
        OwnerDocument?.Tasks.Enqueue(() =>
        {
            if (pending.Cancelled)
            {
                return;
            }

            record.Pending = null;
            FireToggle("toggle", oldState, newState, false, null);
        });
    }

    /// <summary>Shows the element as a popover (the standard's <c>showPopover</c>): a <c>beforetoggle</c> event that a listener can cancel, then the element matches <c>:popover-open</c> and a <c>toggle</c> event follows. Showing an <c>auto</c> popover hides the others it is not inside.</summary>
    /// <param name="source">the element that asked for it (the button of the popover), or null</param>
    /// <exception cref="DomException">the element is not a popover (<see cref="DomException.NotSupportedError"/>), is not in a document, is a modal dialog, or popovers are being hidden (<see cref="DomException.InvalidStateError"/>)</exception>
    public void ShowPopover(Element? source = null) => ShowPopoverInternal(true, source);

    /// <summary>Hides the element as a popover (the standard's <c>hidePopover</c>); the popovers shown from it are hidden first.</summary>
    /// <exception cref="DomException">the element is not a popover (<see cref="DomException.NotSupportedError"/>) or is not in a document (<see cref="DomException.InvalidStateError"/>)</exception>
    public void HidePopover() => HidePopoverInternal(true, true, true, null);

    /// <summary>Shows the popover when it is hidden and hides it when it is showing (the standard's <c>togglePopover</c>), or only does the one that <paramref name="force"/> asks for.</summary>
    /// <param name="force">true to only show it, false to only hide it, or null to do whichever the state calls for</param>
    /// <param name="source">the element that asked for it, or null</param>
    /// <returns>whether the popover is showing afterwards</returns>
    /// <exception cref="DomException">the element is not a popover (<see cref="DomException.NotSupportedError"/>) or cannot be one right now (<see cref="DomException.InvalidStateError"/>)</exception>
    public bool TogglePopover(bool? force = null, Element? source = null)
    {
        if (PopoverOpen && force is null or false)
        {
            HidePopoverInternal(true, true, true, null);
        }
        else if (force is null or true)
        {
            ShowPopoverInternal(true, source);
        }
        else
        {
            CheckPopoverValidity(PopoverOpen, true);
        }

        return PopoverOpen;
    }

    private List<Element> PopoverListFor(Document document) => PopoverType == "hint" ? document.HintPopovers : document.AutoPopovers;

    // The nearest inclusive ancestor that is a showing auto popover.
    private static Element? NearestOpenPopover(Node? node)
    {
        for (var current = node; current is not null; current = current.ParentNode)
        {
            if (current is Element { PopoverType: "auto", PopoverOpen: true } popover)
            {
                return popover;
            }
        }

        return null;
    }

    // The invoker relationship also makes a popover an ancestor: a popover opened from a button inside another popover is its child.
    private static Element? TopmostPopoverAncestor(Element newPopover, List<Element> stack, Element? invoker)
    {
        var positions = new Dictionary<Element, int>();
        var index = 0;
        foreach (var popover in stack)
        {
            positions[popover] = index++;
        }

        positions[newPopover] = index;
        Element? topmost = null;

        void Check(Node? candidate)
        {
            if (NearestOpenPopover(candidate) is { } found && positions.TryGetValue(found, out var position) && (topmost is null || position > positions[topmost]))
            {
                topmost = found;
            }
        }

        Check(invoker);
        for (var parent = newPopover.ParentNode; parent is not null; parent = parent.ParentNode)
        {
            Check(parent);
        }

        return topmost;
    }

    private static void HidePopoversUntil(Element? endpoint, List<Element> stack, bool focusPrevious, bool fireEvents)
    {
        while (stack.Count > 0 && !ReferenceEquals(stack[^1], endpoint))
        {
            var top = stack[^1];
            top.HidePopoverInternal(focusPrevious, fireEvents, false, null);
            if (stack.Count > 0 && ReferenceEquals(stack[^1], top))
            {
                stack.RemoveAt(stack.Count - 1);
            }
        }
    }

    private void ShowPopoverInternal(bool throwExceptions, Element? source)
    {
        if (!CheckPopoverValidity(false, throwExceptions))
        {
            return;
        }

        var document = OwnerDocument!;
        if (document.PopoverHideEvents > 0)
        {
            if (throwExceptions)
            {
                throw new DomException(DomException.InvalidStateError, "Cannot show a popover while popovers are being hidden.");
            }

            return;
        }

        if (!FireToggle("beforetoggle", "closed", "open", true, source) || !CheckPopoverValidity(false, throwExceptions))
        {
            return;
        }

        var type = PopoverType;
        if (type is "auto" or "hint")
        {
            var stack = PopoverListFor(document);
            var ancestor = TopmostPopoverAncestor(this, document.AutoPopovers, source);
            if (type == "hint")
            {
                if (TopmostPopoverAncestor(this, document.HintPopovers, source) is { } hintAncestor)
                {
                    HidePopoversUntil(hintAncestor, document.HintPopovers, false, true);
                }
                else
                {
                    HidePopoversUntil(null, document.HintPopovers, false, true);
                    HidePopoversUntil(ancestor, document.AutoPopovers, false, true);
                }
            }
            else
            {
                HidePopoversUntil(null, document.HintPopovers, false, true);
                HidePopoversUntil(ancestor, document.AutoPopovers, false, true);
            }

            if (!CheckPopoverValidity(false, throwExceptions))
            {
                return;
            }

            stack.Add(this);
            document.EnsurePopoverListeners();
        }

        PopoverState.Showing = true;
        QueueToggle("closed", "open");
    }

    private void HidePopoverInternal(bool focusPrevious, bool fireEvents, bool throwExceptions, Element? source)
    {
        if (!CheckPopoverValidity(true, throwExceptions))
        {
            return;
        }

        var document = OwnerDocument!;
        var type = PopoverType;
        if (type is "auto" or "hint")
        {
            var stack = PopoverListFor(document);
            if (stack.Contains(this))
            {
                HidePopoversUntil(this, stack, focusPrevious, fireEvents);
            }

            if (type == "auto" && document.HintPopovers.Count > 0)
            {
                HidePopoversUntil(null, document.HintPopovers, focusPrevious, fireEvents);
            }

            if (!CheckPopoverValidity(true, throwExceptions))
            {
                return;
            }
        }

        if (fireEvents)
        {
            document.PopoverHideEvents++;
            try
            {
                FireToggle("beforetoggle", "open", "closed", false, source);
            }
            finally
            {
                document.PopoverHideEvents--;
            }

            if (!CheckPopoverValidity(true, throwExceptions))
            {
                return;
            }
        }

        PopoverListFor(document).Remove(this);
        PopoverState.Showing = false;
        QueueToggle("open", "closed");
    }

    // Changing the kind of a showing popover, or taking its attribute off, hides it.
    private void PopoverAttributeChanged(Attr attribute, string? oldValue)
    {
        if (attribute.NamespaceURI is not null)
        {
            return;
        }

        if (attribute.LocalName == "popovertarget" && _popover is { Explicit: not null } record)
        {
            record.Explicit = null;
        }

        if (attribute.LocalName != "popover" || _popover is not { Showing: true } showing || !IsHtmlElement || PopoverTypeOf(oldValue) == PopoverType)
        {
            return;
        }

        if (OwnerDocument is { } document)
        {
            document.AutoPopovers.Remove(this);
            document.HintPopovers.Remove(this);
        }

        showing.Showing = false;
        FireToggle("beforetoggle", "open", "closed", false, null);
        QueueToggle("open", "closed");
    }

    private bool IsPopoverInvoker =>
        IsHtmlElement && (LocalName == "button" || (LocalName == "input" && InputType is "button" or "reset" or "submit" or "image"));

    private Element? ResolvedPopoverTarget()
    {
        if (GetAttribute("popovertarget") is not { } id)
        {
            return null;
        }

        Element? candidate;
        if (_popover?.Explicit is { IsConnected: true } explicitTarget)
        {
            candidate = ReferenceEquals(explicitTarget.GetRootNode(), GetRootNode()) ? explicitTarget : null;
        }
        else
        {
            candidate = GetRootNode() switch
            {
                Document document => document.GetElementById(id),
                DocumentFragment fragment => fragment.GetElementById(id),
                _ => null,
            };
        }

        return candidate?.PopoverType is not null ? candidate : null;
    }

    /// <summary>The popover this button or input opens, closes or toggles when it is activated: the element its <c>popovertarget</c> attribute names (or that was set with the property), when that is a popover in the same tree (the standard's <c>popoverTargetElement</c>). Setting null takes the attribute off.</summary>
    public Element? PopoverTargetElement
    {
        get => ResolvedPopoverTarget();
        set
        {
            if (value is null)
            {
                _popover?.Explicit = null;
                RemoveAttribute("popovertarget");
                return;
            }

            SetAttribute("popovertarget", string.Empty);
            PopoverState.Explicit = value;
        }
    }

    /// <summary>What activating the invoker does to its popover: <c>show</c>, <c>hide</c> or <c>toggle</c> (the standard's <c>popoverTargetAction</c>).</summary>
    public string PopoverTargetAction
    {
        get
        {
            var action = Ascii.ToLower(GetAttribute("popovertargetaction") ?? string.Empty);
            return action is "show" or "hide" ? action : "toggle";
        }

        set => SetAttribute("popovertargetaction", value);
    }

    // The user hides the popover (the Escape key), which is not an error for one that cannot be hidden.
    internal void HidePopoverForUser() => HidePopoverInternal(true, true, false, null);

    internal static void HidePopoversUntilFor(Element? endpoint, List<Element> stack) => HidePopoversUntil(endpoint, stack, false, true);

    // The target an activation uses: only an enabled button, or a button-like input outside a form's submission, invokes.
    private Element? PopoverInvokerTarget()
    {
        if (!IsPopoverInvoker || HasAttribute("disabled"))
        {
            return null;
        }

        var isButtonType = LocalName == "button" ? string.Equals(GetAttribute("type"), "button", StringComparison.OrdinalIgnoreCase) : InputType == "button";
        return Form is not null && !isButtonType ? null : ResolvedPopoverTarget();
    }

    // The popover target attribute activation behavior of the HTML Standard.
    private void RunPopoverTargetActivation()
    {
        if (PopoverInvokerTarget() is not { } target)
        {
            return;
        }

        var action = PopoverTargetAction;
        if (target.PopoverOpen ? action == "show" : action == "hide")
        {
            return;
        }

        if (target.PopoverOpen)
        {
            target.HidePopoverInternal(true, true, false, this);
        }
        else
        {
            target.ShowPopoverInternal(false, this);
        }
    }

    // The nearest showing auto popover a node is in; a click on an invoker whose popover is open counts as inside that popover.
    internal static Element? NearestInvokerOrPopover(Node? node)
    {
        var popover = NearestOpenPopover(node);
        for (var current = node; current is not null; current = current.ParentNode)
        {
            if (current is Element { IsPopoverInvoker: true } invoker && invoker.PopoverInvokerTarget() is { PopoverOpen: true, PopoverType: "auto" } target)
            {
                return target;
            }
        }

        return popover;
    }
}

public sealed partial class Document
{
    internal List<Element> AutoPopovers { get; } = [];

    internal List<Element> HintPopovers { get; } = [];

    // How many beforetoggle events of a hide are being handled: a popover cannot be shown from one (the list is changing under the hide).
    internal int PopoverHideEvents { get; set; }

    private Node? _popoverPressTarget;

    private bool _popoverListeners;

    // Light dismiss and the Escape key listen on the document, the way the user agent handles them before the page does.
    internal void EnsurePopoverListeners()
    {
        if (_popoverListeners)
        {
            return;
        }

        _popoverListeners = true;
        AddEventListener("pointerdown", e => _popoverPressTarget = e.Target as Node, true);
        AddEventListener("pointerup", e =>
        {
            var pressed = _popoverPressTarget;
            _popoverPressTarget = null;
            if (pressed is not null && e.Target is Node released && ReferenceEquals(Element.NearestInvokerOrPopover(pressed), Element.NearestInvokerOrPopover(released)))
            {
                LightDismissPopovers(released);
            }
        }, true);
        AddEventListener("keydown", e =>
        {
            if (e is not KeyboardEvent { Key: "Escape" } || e.DefaultPrevented)
            {
                return;
            }

            if (HintPopovers.Count > 0)
            {
                HintPopovers[^1].HidePopoverForUser();
            }
            else if (AutoPopovers.Count > 0)
            {
                AutoPopovers[^1].HidePopoverForUser();
            }
        });
    }

    private void LightDismissPopovers(Node target)
    {
        if (AutoPopovers.Count == 0 && HintPopovers.Count == 0)
        {
            return;
        }

        var inside = Element.NearestInvokerOrPopover(target);
        if (HintPopovers.Count > 0 && inside?.Popover != "hint")
        {
            Element.HidePopoversUntilFor(null, HintPopovers);
        }

        Element.HidePopoversUntilFor(inside, AutoPopovers);
    }
}
