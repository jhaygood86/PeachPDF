using PeachBrackets.Html.Dom;

namespace PeachBrackets.Html.Entities
{
    /// <summary>
    /// One counter as a box sees it. <paramref name="ScopeParent"/> is set only for a <c>list-item</c> counter
    /// created by a box that a <c>display: contents</c> element lifted out of its element parent: the box tree
    /// no longer says where that counter's scope ends, so the element it is confined to is recorded here (CSS
    /// Lists 3 §4.4.1 - the counter is in scope for its instantiating element, that element's following
    /// siblings and all of their descendants, i.e. for everything inside the element's parent, which is what
    /// <paramref name="ScopeParent"/> names). Null for every other counter, whose scope the box tree already
    /// expresses. <paramref name="Creator"/> is the box (element or pseudo-element) that instantiated the counter: a later
    /// <c>counter-reset</c> of the same name replaces it, rather than nesting inside it, when that box is the resetting box or one of
    /// its previous siblings, and a counter's value is only taken from a counter with the same creator (CSS Lists 3 §4.4.1).
    /// <paramref name="Shadowed"/> is the counter a <c>counter-reset</c> found in scope before it instantiated this one, replaced
    /// in the <paramref name="ParentScope"/> chain or not - what style containment restores after the contained subtree.
    /// <paramref name="IsImplicit"/> marks a counter that no <c>counter-reset</c> created but a <c>counter-increment</c> or
    /// <c>counter-set</c> instantiated; browsers keep one in scope past the wrapper it was first incremented in, which a reset counter
    /// is not.
    /// </summary>
    internal record CssCounter(
        string Name,
        int Value,
        bool IsReversed,
        bool IsNewScope,
        CssCounter? ParentScope,
        CssBox? ScopeParent = null,
        CssBox? Creator = null,
        CssCounter? Shadowed = null,
        bool IsImplicit = false
    );
}
