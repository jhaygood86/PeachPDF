using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Dom;

public partial class Element
{
    private static readonly string[] ListedLocalNames = ["button", "fieldset", "input", "object", "output", "select", "textarea"];

    /// <summary>Whether the element is one a form can own: <c>button</c>, <c>fieldset</c>, <c>input</c>, <c>object</c>, <c>output</c>, <c>select</c> or <c>textarea</c> (a "listed" element).</summary>
    public bool IsFormListed => IsHtmlElement && Array.IndexOf(ListedLocalNames, LocalName) >= 0;

    /// <summary>
    /// The form that owns the element (the standard's <c>form</c> of a form control): the <c>form</c> element named by its <c>form</c> attribute when it has one, else the closest <c>form</c> above it; null when there is none,
    /// when the attribute names no form, and for an element that is not <see cref="IsFormListed"/>.
    /// </summary>
    public Element? Form
    {
        get
        {
            if (!IsFormListed)
            {
                return null;
            }

            if (GetAttribute("form") is { } id)
            {
                var target = GetRootNode() switch
                {
                    Document document => document.GetElementById(id),
                    DocumentFragment fragment => fragment.GetElementById(id),
                    _ => null,
                };
                return target is { IsHtmlElement: true, LocalName: "form" } ? target : null;
            }

            for (var parent = ParentNode; parent is not null; parent = parent.ParentNode)
            {
                if (parent is Element { IsHtmlElement: true, LocalName: "form" } form)
                {
                    return form;
                }
            }

            return null;
        }
    }

    /// <summary>
    /// For a <c>form</c> element, the controls it owns in tree order (the standard's <c>elements</c>): the listed elements of the tree it is in whose <see cref="Form"/> it is, without the <c>input</c> elements of type <c>image</c>.
    /// Empty for any other element.
    /// </summary>
    public IReadOnlyList<Element> FormElements
    {
        get
        {
            if (!IsHtmlElement || LocalName != "form")
            {
                return [];
            }

            const string listed = "button,fieldset,input,object,output,select,textarea";
            IReadOnlyList<Element> candidates = GetRootNode() switch
            {
                Document document => document.QuerySelectorAll(listed),
                DocumentFragment fragment => fragment.QuerySelectorAll(listed),
                Element element => element.QuerySelectorAll(listed),
                _ => [],
            };

            return [.. candidates.Where(each => ReferenceEquals(each.Form, this) && !(each.LocalName == "input" && string.Equals(each.GetAttribute("type"), "image", StringComparison.OrdinalIgnoreCase)))];
        }
    }

    /// <summary>
    /// For a <c>form</c> element, submits it as a click on a submit button does (the standard's <c>requestSubmit</c>): the controls are validated unless the form has <c>novalidate</c> or the button
    /// <c>formnovalidate</c>, a cancelable <c>submit</c> event is fired, and when neither stops it <see cref="Document.FormSubmitted"/> is raised.
    /// </summary>
    /// <param name="submitter">the submit button, or null</param>
    public void RequestSubmit(Element? submitter = null)
    {
        if (!IsHtmlElement || LocalName != "form" || OwnerDocument is not { } document)
        {
            return;
        }

        if (!HasAttribute("novalidate") && submitter?.HasAttribute("formnovalidate") != true && !CheckValidity())
        {
            return;
        }

        if (!DispatchEvent(new Event("submit", new EventInit { Bubbles = true, Cancelable = true })))
        {
            return;
        }

        document.RaiseFormSubmitted(this, submitter);
    }

    /// <summary>For a <c>form</c> element, submits it without validation and without a <c>submit</c> event (the standard's <c>submit()</c>): <see cref="Document.FormSubmitted"/> is raised.</summary>
    public void Submit()
    {
        if (IsHtmlElement && LocalName == "form")
        {
            OwnerDocument?.RaiseFormSubmitted(this, null);
        }
    }

    /// <summary>
    /// For a <c>form</c> element, the name and value of each control that takes part in a submission, in tree order (the standard's "constructing the entry list"): controls with a name that are not
    /// disabled; a check box or radio button only when checked; each selected option of a drop-down; the button that submitted the form (an image button sends <c>name.x</c> and <c>name.y</c> as 0).
    /// File inputs are left out. Empty for any other element.
    /// </summary>
    /// <param name="submitter">the submit button, or null</param>
    /// <returns>the entries</returns>
    public IReadOnlyList<KeyValuePair<string, string>> ConstructEntryList(Element? submitter = null)
    {
        var entries = new List<KeyValuePair<string, string>>();
        foreach (var control in FormElements)
        {
            var name = control.GetAttribute("name");
            if (string.IsNullOrEmpty(name) || control.IsDisabledControl())
            {
                continue;
            }

            switch (control.LocalName)
            {
                case "button":
                    if (ReferenceEquals(control, submitter))
                    {
                        entries.Add(new(name, control.GetAttribute("value") ?? string.Empty));
                    }

                    break;
                case "select":
                    entries.AddRange(control.SelectedOptions.Where(option => !option.HasAttribute("disabled")).Select(option => new KeyValuePair<string, string>(name, option.Value)));
                    break;
                case "textarea":
                    entries.Add(new(name, control.Value));
                    break;
                case "input":
                    var type = control.InputType;
                    if (type is "checkbox" or "radio")
                    {
                        if (control.Checked)
                        {
                            entries.Add(new(name, control.GetAttribute("value") ?? "on"));
                        }
                    }
                    else if (type is "submit" or "image")
                    {
                        if (ReferenceEquals(control, submitter))
                        {
                            entries.Add(new(name, control.GetAttribute("value") ?? string.Empty));
                        }
                    }
                    else if (type is not ("button" or "reset" or "file"))
                    {
                        entries.Add(new(name, control.Value));
                    }

                    break;
            }
        }

        if (submitter is { LocalName: "input" } image && image.InputType == "image")
        {
            var imageName = image.GetAttribute("name");
            entries.Add(new(string.IsNullOrEmpty(imageName) ? "x" : imageName + ".x", "0"));
            entries.Add(new(string.IsNullOrEmpty(imageName) ? "y" : imageName + ".y", "0"));
        }

        return entries;
    }
}
