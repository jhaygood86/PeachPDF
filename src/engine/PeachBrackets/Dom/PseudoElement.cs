using PeachBrackets.Html;
using PeachBrackets.Html.Dom;
using System;
using System.Collections.Generic;

namespace PeachBrackets.Dom;

/// <summary>
/// A pseudo-element of an element (<c>::before</c>, <c>::after</c>, <c>::marker</c>, <c>::first-letter</c>, <c>::first-line</c>, <c>::placeholder</c>, <c>::selection</c>,
/// <c>::highlight()</c>...), as a virtual child of the element it is made from: owned by <see cref="Element.PseudoElements"/>, never in its <see cref="Node.ChildNodes"/>, a query, a
/// mutation record or a serialization. It is not a <see cref="Node"/>. What it holds is the style the element cascade makes for it, and a view of itself for the selector engine
/// (no tag, no attributes, no children, the originating element as its parent), so that a rule whose subject names it is matched the one way, against the element it is a child of.
/// Boxes made for it (when it has one) take that style.
/// </summary>
internal sealed class PseudoElement : ICssDomNode
{
    internal PseudoElement(string name, Element originating, PseudoElement? via = null)
    {
        Name = name;
        Originating = originating;
        Via = via;
    }

    /// <summary>
    /// The pseudo-element this one hangs on, for a pseudo-element of a pseudo-element (the <c>::marker</c> of a <c>::before</c> that is a list item); null for one of the element itself. Such a pseudo-element
    /// is not in <see cref="Element.PseudoElements"/>: the one it hangs on owns it (<see cref="Nested"/>), and a rule's compound is matched against that one, as it is against an element.
    /// </summary>
    internal PseudoElement? Via { get; }

    /// <summary>The pseudo-elements of this pseudo-element, made when a box that has one is.</summary>
    internal List<PseudoElement>? Nested { get; private set; }

    /// <summary>The pseudo-element of this name this one has, made when it has none.</summary>
    internal PseudoElement AddNested(string name)
    {
        if (Nested is { } list)
        {
            foreach (var known in list)
                if (known.Name == name) return known;
        }

        var made = new PseudoElement(name, Originating, this);
        (Nested ??= []).Add(made);
        return made;
    }

    /// <summary>The name of the pseudo-element as a selector says it: <c>before</c>, <c>after</c>, <c>marker</c>, <c>first-letter</c>, <c>highlight(name)</c>...</summary>
    internal string Name { get; }

    /// <summary>The element the pseudo-element is a child of.</summary>
    internal Element Originating { get; }

    /// <summary>
    /// The style the element cascade made for it before box generation adjusts it (what step 9 of the cascade leaves), null until it is made. A style no box was made for (<c>::placeholder</c>,
    /// <c>::selection</c>) is read from here as it is.
    /// </summary>
    internal ComputedStyle? CascadedStyle { get; set; }

    /// <summary>The builder the style was made on, which also holds what is kept beside a style (the logical-property declarations).</summary>
    internal StyleBuilder? Builder { get; set; }

    /// <summary>Whether a rule that reads the interaction state was among the candidates matching offered the pseudo-element (see <see cref="Element.HasStatefulCandidates"/>).</summary>
    internal bool HasStatefulCandidates { get; private set; }

    /// <summary>Whether one of those rules reads state other than the pseudo-element's own.</summary>
    internal bool HasRelationalStatefulCandidates { get; private set; }

    internal void NoteStatefulCandidate(bool ownStateOnly)
    {
        HasStatefulCandidates = true;
        if (!ownStateOnly) HasRelationalStatefulCandidates = true;
    }

    #region ICssDomNode

    string? ICssDomNode.TagName => null;

    string? ICssDomNode.GetAttribute(string name) => null;

    StringComparison ICssDomNode.NameComparison => Originating.IsHtmlElement ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    ICssDomNode? ICssDomNode.Parent => (ICssDomNode?)Via ?? Originating;

    IReadOnlyList<ICssDomNode> ICssDomNode.Children => [];

    bool ICssDomNode.IsRoot => false;

    bool ICssDomNode.IsEmpty => true;

    Dictionary<string, string>? ICssDomNode.CustomProperties { get; set; }

    #endregion
}
