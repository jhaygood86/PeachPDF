using PeachBrackets.Html.Dom;
using System.Collections.Generic;

namespace PeachBrackets.Dom;

public partial class Element
{
    /// <summary>
    /// The style the cascade gave the element before box generation adjusted it (a positioned box is blockified, an item of a flex or grid container is, a fixed box in
    /// containment becomes absolute, <c>display: contents</c> is resolved): what the element computes to, not what the box laid out is. Set by the cascade of the page's boxes
    /// each time they are made.
    /// </summary>
    internal ComputedStyle? CascadedStyle { get; set; }

    /// <summary>
    /// Whether a rule that reads the interaction state (<c>:hover</c>, <c>:active</c>, <c>:focus</c> and the like) was among the candidates matching offered the element, whether or not it
    /// matched: what a change of that state can restyle. The same fact <c>CssBox.HasStatefulCandidates</c> keeps for a box.
    /// </summary>
    internal bool HasStatefulCandidates { get; private set; }

    /// <summary>Whether one of those rules reads state other than the element's own (a combinator, <c>:has()</c>, <c>:is()</c>...), so it can match differently when only another element's state changed.</summary>
    internal bool HasRelationalStatefulCandidates { get; private set; }

    /// <summary>The pseudo-elements the match of the element's rules is finding, while a match is under way (<c>CssData</c>'s gather installs it); null otherwise.</summary>
    internal PseudoMatchSink? PseudoMatch { get; set; }

    /// <summary>
    /// The pseudo-elements (<c>before</c>, <c>after</c>, <c>marker</c>, <c>first-letter</c>...) some rule matched the element for, in the order they were found, each once; null when none was. They are
    /// virtual children of the element: never in its <see cref="Node.ChildNodes"/>, a query or a serialization. Made by the match of the element's rules, kept until the next match.
    /// </summary>
    internal List<PseudoElement>? PseudoElements { get; set; }

    /// <summary>The pseudo-element of this name the element has, or null.</summary>
    internal PseudoElement? PseudoElementNamed(string name)
    {
        if (PseudoElements is { } list)
        {
            foreach (var pseudo in list)
                if (pseudo.Name == name) return pseudo;
        }

        return null;
    }

    /// <summary>Adds the pseudo-element of this name the element has, once, in the order they are found.</summary>
    internal PseudoElement AddPseudoElement(string name)
    {
        if (PseudoElementNamed(name) is { } known) return known;

        var made = new PseudoElement(name, this);
        (PseudoElements ??= []).Add(made);
        return made;
    }

    internal void NoteStatefulCandidate(bool ownStateOnly)
    {
        HasStatefulCandidates = true;
        if (!ownStateOnly) HasRelationalStatefulCandidates = true;
    }
}
