using System;

namespace PeachBrackets.Dom;

// The activation behavior of the elements a click acts on (HTML Standard, "activation behavior"): a checkbox is toggled before the listeners of the click run and put back when one
// cancels it, and fires input and change when none does; a link is followed when none does.
public partial class Element
{
    private bool IsCheckbox => LocalName.Equals("input", StringComparison.OrdinalIgnoreCase) && string.Equals(GetAttribute("type"), "checkbox", StringComparison.OrdinalIgnoreCase);

    private bool IsLink => LocalName.ToLowerInvariant() is "a" or "area" && HasAttribute("href");

    internal override bool HasActivationBehavior
    {
        get
        {
            if (HasAttribute("disabled"))
            {
                return false;
            }

            var tag = LocalName.ToLowerInvariant();
            return tag is "button" or "select" or "textarea" or "summary" or "label"
                || (tag == "input" && !string.Equals(GetAttribute("type"), "hidden", StringComparison.OrdinalIgnoreCase))
                || (tag is "a" or "area" && HasAttribute("href"));
        }
    }

    internal override void LegacyPreActivationBehavior(Event e)
    {
        if (!IsCheckbox)
        {
            return;
        }

        var wasChecked = HasAttribute("checked");
        e.ActivationState = wasChecked;
        if (wasChecked)
        {
            RemoveAttribute("checked");
        }
        else
        {
            SetAttribute("checked", string.Empty);
        }
    }

    internal override void LegacyCanceledActivationBehavior(Event e)
    {
        if (e.ActivationState is not bool wasChecked)
        {
            return;
        }

        if (wasChecked)
        {
            SetAttribute("checked", string.Empty);
        }
        else
        {
            RemoveAttribute("checked");
        }
    }

    internal override void ActivationBehavior(Event e)
    {
        if (e.ActivationState is bool)
        {
            DispatchEvent(new Event("input", new EventInit { Bubbles = true }));
            DispatchEvent(new Event("change", new EventInit { Bubbles = true }));
        }

        RunPopoverTargetActivation();

        if (IsLink)
        {
            OwnerDocument?.RaiseLinkActivated(this);
        }
    }
}

public sealed partial class Document
{
    /// <summary>Told when a click that nothing canceled activated a link (an <c>a</c> or <c>area</c> element with an <c>href</c>): what following it means (a navigation, a script address) is the host's to decide.</summary>
    public event Action<Element>? LinkActivated;

    internal void RaiseLinkActivated(Element link) => LinkActivated?.Invoke(link);
}
