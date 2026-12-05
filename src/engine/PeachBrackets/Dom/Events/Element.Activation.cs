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
        else if (IsSubmitButton && !IsDisabledControl() && Form is { } form)
        {
            form.RequestSubmit(this);
        }
    }

    // A button that submits its form: a button element whose type is not button or reset, or an input of type submit or image.
    private bool IsSubmitButton => IsHtmlElement && (LocalName == "button"
        ? GetAttribute("type")?.Trim().ToLowerInvariant() is not ("button" or "reset")
        : LocalName == "input" && InputType is "submit" or "image");
}

public sealed partial class Document
{
    /// <summary>Told when a click that nothing canceled activated a link (an <c>a</c> or <c>area</c> element with an <c>href</c>): what following it means (a navigation, a script address) is the host's to decide.</summary>
    public event Action<Element>? LinkActivated;

    internal void RaiseLinkActivated(Element link) => LinkActivated?.Invoke(link);

    /// <summary>
    /// Told when a form is submitted (a submit button was clicked and nothing canceled the click or the <c>submit</c> event, or <see cref="Element.Submit"/> was called): the form, and the button
    /// that submitted it (null when none). What submitting means - which address, which frame - is the host's to decide; <see cref="Element.ConstructEntryList"/> gives it the data.
    /// </summary>
    public event Action<Element, Element?>? FormSubmitted;

    internal void RaiseFormSubmitted(Element form, Element? submitter) => FormSubmitted?.Invoke(form, submitter);
}
