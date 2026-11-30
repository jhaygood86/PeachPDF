using System;
using System.Linq;
using System.Text.RegularExpressions;

namespace PeachBrackets.Dom;

public sealed partial class Document
{
    private Element? _focused;

    /// <summary>The element that has the focus, or null: the document's focused area, which <c>:focus</c> matches. It is none once the element is out of the tree.</summary>
    public Element? FocusedElement => _focused is { IsConnected: true } focused ? focused : null;

    /// <summary>Moves the focus without any event: a host that shows the page and has its own focus passes it in.</summary>
    /// <param name="element">the element, or null</param>
    public void SetFocusedElement(Element? element)
    {
        if (ReferenceEquals(_focused, element))
        {
            return;
        }

        _focused = element;

        // :focus changes what is styled: whoever keeps a layout of the document is told.
        FocusMoved?.Invoke();
    }

    internal event Action? FocusMoved;

    /// <summary>The element that has the focus as this document sees it (the standard's <c>activeElement</c>): one inside a shadow tree is its host, and the body when nothing has the focus.</summary>
    public Element? ActiveElement => ActiveIn(this) ?? Body;

    internal Element? ActiveIn(Node scope)
    {
        var current = FocusedElement;
        while (current is not null)
        {
            var root = current.GetRootNode();
            if (ReferenceEquals(root, scope))
            {
                return current;
            }

            if (root is not ShadowRoot shadow)
            {
                return null;
            }

            current = shadow.Host;
        }

        return null;
    }

    /// <summary>Gives the focus to the first element with an <c>autofocus</c> attribute that can have it, when nothing has it (what a page does once it is parsed).</summary>
    public void RunAutofocus()
    {
        if (FocusedElement is not null)
        {
            return;
        }

        foreach (var candidate in QuerySelectorAll("[autofocus]"))
        {
            if (candidate.IsFocusable())
            {
                candidate.Focus();
                return;
            }
        }
    }
}

public sealed partial class ShadowRoot
{
    /// <summary>The element of this tree that has the focus (the standard's <c>activeElement</c>), or null.</summary>
    public Element? ActiveElement => OwnerDocument?.ActiveIn(this);
}

public partial class Element
{
    private static readonly Regex TabIndexValue = new(@"^\s*[+-]?\d+\s*$", RegexOptions.CultureInvariant);

    /// <summary>Gives the focus to the element when it can have it (the standard's <c>focus</c>): <c>blur</c> and <c>focusout</c> go to the element that had it, then <c>focus</c> and <c>focusin</c> to this one.</summary>
    public void Focus()
    {
        if (!IsFocusable() || OwnerDocument is not { } document)
        {
            return;
        }

        var old = document.FocusedElement;
        if (ReferenceEquals(old, this))
        {
            return;
        }

        document.SetFocusedElement(this);
        if (old is not null)
        {
            old.FireFocusEvent("blur", this, bubbles: false);
            old.FireFocusEvent("focusout", this, bubbles: true);
        }

        if (ReferenceEquals(document.FocusedElement, this))
        {
            FireFocusEvent("focus", old, bubbles: false);
            FireFocusEvent("focusin", old, bubbles: true);
        }
    }

    /// <summary>Takes the focus away from the element when it has it (the standard's <c>blur</c>).</summary>
    public void Blur()
    {
        if (OwnerDocument is not { } document || !ReferenceEquals(document.FocusedElement, this))
        {
            return;
        }

        document.SetFocusedElement(null);
        FireFocusEvent("blur", null, bubbles: false);
        FireFocusEvent("focusout", null, bubbles: true);
    }

    private void FireFocusEvent(string type, Element? related, bool bubbles) =>
        DispatchTrustedEvent(new FocusEvent(type, new EventInit { Bubbles = bubbles, Composed = true }, related));

    /// <summary>Whether the element can take the focus: a link, an enabled form control, an element with a <c>tabindex</c> or <c>contenteditable</c>, the first <c>summary</c> of a <c>details</c>, an <c>iframe</c>; not one that is hidden, inert or in a popover that is not showing.</summary>
    /// <returns>whether it can</returns>
    public bool IsFocusable()
    {
        if (!IsConnected || BlockedByAncestor())
        {
            return false;
        }

        var tag = LocalName;
        if (GetAttribute("tabindex") is { } tabindex && TabIndexValue.IsMatch(tabindex))
        {
            return !(tag is "button" or "input" or "select" or "textarea" && IsDisabledControl());
        }

        switch (tag)
        {
            case "a" or "area":
                return HasAttribute("href");
            case "button" or "select" or "textarea":
                return !IsDisabledControl();
            case "input":
                return !string.Equals(GetAttribute("type"), "hidden", StringComparison.OrdinalIgnoreCase) && !IsDisabledControl();
            case "summary":
                return ParentNode is Element { LocalName: "details" } details && ReferenceEquals(this, details.FirstElementChild);
            case "iframe":
                return true;
        }

        var editable = GetAttribute("contenteditable");
        return editable is not null && !string.Equals(editable, "false", StringComparison.OrdinalIgnoreCase);
    }

    private bool IsDisabledControl()
    {
        if (HasAttribute("disabled"))
        {
            return true;
        }

        for (var parent = ParentNode; parent is not null; parent = parent.ParentNode)
        {
            if (parent is Element { LocalName: "fieldset" } fieldset && fieldset.HasAttribute("disabled"))
            {
                var legend = fieldset.Children.FirstOrDefault(child => child.LocalName == "legend");
                if (legend is null || !legend.Contains(this))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool BlockedByAncestor()
    {
        for (Node? node = this; node is Element element; node = node.ParentNode)
        {
            if (element.HasAttribute("hidden") && element.GetAttribute("hidden") != "until-found")
            {
                return true;
            }

            if (element.HasAttribute("inert"))
            {
                return true;
            }

            if (element.HasAttribute("popover") && !element.PopoverOpen)
            {
                return true;
            }
        }

        return false;
    }
}
