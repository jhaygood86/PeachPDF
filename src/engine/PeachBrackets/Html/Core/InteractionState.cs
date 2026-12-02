using PeachBrackets.Css;
using System;
using System.Collections.Generic;

namespace PeachBrackets.Html
{
    /// <summary>
    /// What the user is doing to the document right now, as the selectors <c>:hover</c>, <c>:active</c>, <c>:focus</c>, <c>:focus-visible</c> and
    /// <c>:focus-within</c> see it. An element is named by the DOM element the box was made of, which is the same one after the load that applies a change of state.
    /// </summary>
    internal sealed class InteractionState
    {
        public HashSet<PeachBrackets.Dom.Element> Hover { get; init; } = [];

        public HashSet<PeachBrackets.Dom.Element> Active { get; init; } = [];

        public HashSet<PeachBrackets.Dom.Element> FocusWithin { get; init; } = [];

        /// <summary>The focused element, or null.</summary>
        public PeachBrackets.Dom.Element? Focused { get; init; }

        /// <summary>Whether <paramref name="node"/> is the focused element.</summary>
        public bool IsFocused(PeachBrackets.Dom.Element? node) => node is not null && ReferenceEquals(Focused, node);

        public bool FocusVisible { get; init; }

        public static bool IsStatePseudoClass(string name) =>
            name.Equals(PseudoClassNames.Hover, StringComparison.OrdinalIgnoreCase)
            || name.Equals(PseudoClassNames.Active, StringComparison.OrdinalIgnoreCase)
            || name.Equals(PseudoClassNames.Focus, StringComparison.OrdinalIgnoreCase)
            || name.Equals(PseudoClassNames.FocusVisible, StringComparison.OrdinalIgnoreCase)
            || name.Equals(PseudoClassNames.FocusWithin, StringComparison.OrdinalIgnoreCase);

        public bool Matches(string name, PeachBrackets.Dom.Element? node)
        {
            if (node is null)
                return false;

            if (name.Equals(PseudoClassNames.Hover, StringComparison.OrdinalIgnoreCase)) return Hover.Contains(node);
            if (name.Equals(PseudoClassNames.Active, StringComparison.OrdinalIgnoreCase)) return Active.Contains(node);
            if (name.Equals(PseudoClassNames.Focus, StringComparison.OrdinalIgnoreCase)) return IsFocused(node);
            if (name.Equals(PseudoClassNames.FocusVisible, StringComparison.OrdinalIgnoreCase)) return IsFocused(node) && FocusVisible;
            return FocusWithin.Contains(node);
        }

        public bool SameAs(InteractionState other) =>
            ReferenceEquals(Focused, other.Focused) && FocusVisible == other.FocusVisible
            && Hover.SetEquals(other.Hover) && Active.SetEquals(other.Active) && FocusWithin.SetEquals(other.FocusWithin);

        /// <summary>The elements whose state differs between two states, in any of the five pseudo-classes.</summary>
        public static HashSet<PeachBrackets.Dom.Element> Difference(InteractionState a, InteractionState b)
        {
            var changed = new HashSet<PeachBrackets.Dom.Element>(a.Hover);
            changed.SymmetricExceptWith(b.Hover);

            var active = new HashSet<PeachBrackets.Dom.Element>(a.Active);
            active.SymmetricExceptWith(b.Active);
            changed.UnionWith(active);

            var within = new HashSet<PeachBrackets.Dom.Element>(a.FocusWithin);
            within.SymmetricExceptWith(b.FocusWithin);
            changed.UnionWith(within);

            if (!ReferenceEquals(a.Focused, b.Focused) || a.FocusVisible != b.FocusVisible)
            {
                if (a.Focused is not null) changed.Add(a.Focused);
                if (b.Focused is not null) changed.Add(b.Focused);
            }

            return changed;
        }
    }
}
