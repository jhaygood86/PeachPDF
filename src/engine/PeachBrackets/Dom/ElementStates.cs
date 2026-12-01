using PeachBrackets.Css;
using System;
using System.Linq;

namespace PeachBrackets.Dom;

/// <summary>
/// What the selector engine asks of an element beyond its name, attributes and place in the tree: the pseudo-classes that follow the form and link state
/// of the attributes it has now (<c>:checked</c>, <c>:disabled</c>, <c>:required</c>, <c>:read-write</c>, <c>:any-link</c>, <c>:placeholder-shown</c>...).
/// The same answers <c>FormStateSelectors</c> gives for a box, over the DOM.
/// </summary>
internal static class ElementStates
{
    // What the element's attributes are for matching: the ones a host changed on it count in place of its own while the cascade runs over the page (Element.MatchingOverrides).
    private static bool Has(Element element, string name) => element.SelectorAttribute(name) is not null;

    private static string? Get(Element element, string name) => element.SelectorAttribute(name);
    /// <summary>Whether the form-state pseudo-class <paramref name="name"/> matches <paramref name="element"/>.</summary>
    public static bool Matches(string name, Element element)
    {
        if (!element.IsHtmlElement)
        {
            return false;
        }

        var tag = element.LocalName.ToLowerInvariant();
        if (name == PseudoClassNames.PopoverOpen)
            return element.PopoverOpen;
        if (name == PseudoClassNames.Open)
            return tag is "details" or "dialog" && Has(element, "open");
        if (name == PseudoClassNames.Checked)
            return IsChecked(element, tag);
        if (name == PseudoClassNames.Disabled)
            return CanBeDisabled(tag) && IsDisabled(element, tag);
        if (name == PseudoClassNames.Enabled)
            return CanBeDisabled(tag) && !IsDisabled(element, tag);
        if (name == PseudoClassNames.Required)
            return CanBeRequired(element, tag) && Has(element, "required");
        if (name == PseudoClassNames.Optional)
            return CanBeRequired(element, tag) && !Has(element, "required");
        if (name == PseudoClassNames.ReadWrite)
            return IsReadWrite(element, tag);
        if (name == PseudoClassNames.ReadOnly)
            return !IsReadWrite(element, tag);

        return false;
    }

    /// <summary>Whether the element is a link (<c>:link</c>, <c>:any-link</c>): an <c>a</c> element with an <c>href</c>.</summary>
    public static bool IsLink(Element element) => element is { LocalName: "a" } && Has(element, "href") && (element.IsHtmlElement || element.NamespaceURI == Namespaces.Svg || element.NamespaceURI == Namespaces.MathMl);

    /// <summary>Whether a text field with a <c>placeholder</c> has no value, so the placeholder shows (<c>:placeholder-shown</c>).</summary>
    public static bool IsPlaceholderShown(Element element)
    {
        if (!element.IsHtmlElement || element.LocalName is not ("input" or "textarea") || !Has(element, "placeholder") || !string.IsNullOrEmpty(Get(element, "value")))
        {
            return false;
        }

        if (element.LocalName == "textarea")
        {
            return true;
        }

        return (Get(element, "type") ?? "text").ToLowerInvariant() switch
        {
            "text" or "search" or "tel" or "url" or "email" or "password" or "number" => true,
            "hidden" or "date" or "month" or "week" or "time" or "datetime-local" or "range" or "color" or "checkbox" or "radio" or "file"
                or "submit" or "image" or "reset" or "button" => false,
            _ => true,
        };
    }

    private static string TypeOf(Element element) => (Get(element, "type") ?? string.Empty).Trim().ToLowerInvariant();

    private static bool IsChecked(Element element, string tag) => tag switch
    {
        "input" => TypeOf(element) is "checkbox" or "radio" && Has(element, "checked"),
        "option" => Has(element, "selected"),
        _ => false,
    };

    private static bool CanBeDisabled(string tag) => tag is "button" or "input" or "select" or "textarea" or "fieldset" or "optgroup" or "option";

    // Disabled by its own attribute, by a disabled fieldset around it (except inside that fieldset's first legend), or, for an option, by its optgroup.
    private static bool IsDisabled(Element element, string tag)
    {
        if (Has(element, "disabled"))
        {
            return true;
        }

        if (tag == "option" && element.ParentNode is Element { LocalName: "optgroup" } group && Has(group, "disabled"))
        {
            return true;
        }

        Element? legendOnPath = null;
        for (var parent = element.ParentNode as Element; parent is not null; parent = parent.ParentNode as Element)
        {
            if (parent.IsHtmlElement && parent.LocalName == "legend")
            {
                legendOnPath = parent;
            }

            if (!parent.IsHtmlElement || parent.LocalName != "fieldset" || !Has(parent, "disabled"))
            {
                continue;
            }

            if (legendOnPath is null || !ReferenceEquals(parent.ChildNodes.OfType<Element>().FirstOrDefault(e => e.IsHtmlElement && e.LocalName == "legend"), legendOnPath))
            {
                return true;
            }
        }

        return false;
    }

    private static bool CanBeRequired(Element element, string tag) => tag switch
    {
        "select" or "textarea" => true,
        "input" => TypeOf(element) is not ("hidden" or "range" or "color" or "button" or "submit" or "reset" or "image"),
        _ => false,
    };

    private static bool IsReadWrite(Element element, string tag)
    {
        if (tag == "textarea")
        {
            return !Has(element, "readonly") && !IsDisabled(element, tag);
        }

        if (tag == "input")
        {
            var type = TypeOf(element);
            var editable = type is "" or "text" or "search" or "url" or "tel" or "email" or "password" or "number" or "date" or "datetime-local" or "month" or "week" or "time";
            return editable && !Has(element, "readonly") && !IsDisabled(element, tag);
        }

        return Get(element, "contenteditable") is { } editableValue && !editableValue.Equals("false", StringComparison.OrdinalIgnoreCase);
    }
}
