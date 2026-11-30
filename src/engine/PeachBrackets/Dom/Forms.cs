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
}
