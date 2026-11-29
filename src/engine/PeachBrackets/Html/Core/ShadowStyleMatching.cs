using PeachBrackets.Css;
using PeachBrackets.Html.Dom;
using System;
using System.Collections.Generic;

namespace PeachBrackets.Html
{
    /// <summary>
    /// What the selectors that cross a shadow tree's boundary (<see cref="ShadowSelector"/>) are matched against. A style sheet belongs to one tree, and what
    /// <c>:host</c>, <c>::slotted()</c> and <c>::part()</c> mean depends on which: the cascade says so here before it asks a rule's selector about a box, and the
    /// answer is read back by the selector's matcher.
    /// </summary>
    internal struct ShadowMatchState
    {
        /// <summary>The shadow tree whose style sheet the rule is in, which <c>:host</c> is the host of; null for a document's own rules.</summary>
        public ShadowRootInfo? RuleScope;

        /// <summary>For <c>::slotted()</c>: the node assigned to the slot the rule is being matched against.</summary>
        public CssBox? Slotted;

        /// <summary>For <c>::part()</c>: the element of the shadow tree the rule is being matched against the host of.</summary>
        public CssBox? PartTarget;

        /// <summary>For <c>::part()</c>: the part names <see cref="PartTarget"/> has at the tree the rule is in (its own, or the ones <c>exportparts</c> passed up to it).</summary>
        public HashSet<string>? PartNames;
    }

    internal static class ShadowStyleMatching
    {
        [ThreadStatic]
        internal static ShadowMatchState State;

        /// <summary>Which kinds of shadow selector end the subject of a rule's selector: those are the rules that style across the boundary.</summary>
        [Flags]
        internal enum SubjectKinds
        {
            None = 0,
            Host = 1,
            Slotted = 2,
            Part = 4,
        }

        internal static SubjectKinds SubjectKindsOf(ISelector selector)
        {
            switch (selector)
            {
                case ShadowSelector shadow:
                    return shadow.Kind switch
                    {
                        ShadowSelectorKind.Host or ShadowSelectorKind.HostContext => SubjectKinds.Host,
                        ShadowSelectorKind.Slotted => SubjectKinds.Slotted,
                        _ => SubjectKinds.Part,
                    };
                case ComplexSelector complex:
                    return complex.Subject is { } subject ? SubjectKindsOf(subject) : SubjectKinds.None;
                case ListSelector list:
                    {
                        var kinds = SubjectKinds.None;
                        foreach (var member in list)
                            kinds |= SubjectKindsOf(member);
                        return kinds;
                    }
                case CompoundSelector compound:
                    {
                        var kinds = SubjectKinds.None;
                        foreach (var member in compound)
                            kinds |= member is ShadowSelector ? SubjectKindsOf(member) : SubjectKinds.None;
                        return kinds;
                    }
                default:
                    return SubjectKinds.None;
            }
        }

        /// <summary>The parent a selector's ancestor search goes through, which crosses from a shadow root to its host.</summary>
        private static CssBox? ShadowIncludingParent(CssBox box) =>
            box.OwnedShadowRoot?.Host ?? ((ICssDomNode)box).Parent as CssBox;

        /// <summary>Whether <paramref name="box"/> is, for this tree's rules, the host: the element itself, or the root box of the tree that stands for it as the parent of the tree's top-level boxes.</summary>
        private static CssBox? HostOf(CssBox box, ShadowRootInfo? scope)
        {
            if (scope is null)
                return null;

            if (box.ShadowRoot is not null && ReferenceEquals(box.ShadowRoot, scope))
                return box;

            return box.OwnedShadowRoot is not null && ReferenceEquals(box.OwnedShadowRoot, scope) ? scope.Host : null;
        }

        internal static bool Matches(ShadowSelector selector, ICssDomNode? node, Func<ISelector, ICssDomNode?, bool> matchInner)
        {
            if (node is not CssBox box)
                return false;

            var state = State;
            switch (selector.Kind)
            {
                case ShadowSelectorKind.Host:
                    return HostOf(box, state.RuleScope) is { } host && (selector.Inner is null || matchInner(selector.Inner, host));

                case ShadowSelectorKind.HostContext:
                    {
                        if (HostOf(box, state.RuleScope) is not { } contextHost)
                            return false;

                        // The host, or any of its (shadow-including) ancestors.
                        for (var current = contextHost; current is not null; current = ShadowIncludingParent(current))
                        {
                            if (matchInner(selector.Inner!, current))
                                return true;
                        }

                        return false;
                    }

                case ShadowSelectorKind.Slotted:
                    return state.Slotted is { } slotted && matchInner(selector.Inner!, slotted);

                default:
                    {
                        if (state.PartTarget is null || state.PartNames is not { } names)
                            return false;

                        foreach (var part in selector.Parts)
                        {
                            if (!names.Contains(part))
                                return false;
                        }

                        return true;
                    }
            }
        }

        /// <summary>The names in an element's <c>part</c> attribute.</summary>
        internal static HashSet<string> PartNamesOf(CssBox box)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (box.HtmlTag?.TryGetAttribute("part") is { Length: > 0 } text)
            {
                foreach (var name in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                    names.Add(name);
            }

            return names;
        }

        /// <summary>
        /// The part names a host passes on through its <c>exportparts</c> attribute (<c>inner</c>, <c>inner: outer</c>, <c>inner, other: renamed</c>) for the
        /// names the element inside it has: what the tree the host is in can style it by.
        /// </summary>
        internal static HashSet<string> ExportedNames(CssBox host, HashSet<string> inner)
        {
            var exported = new HashSet<string>(StringComparer.Ordinal);
            if (host.HtmlTag?.TryGetAttribute("exportparts") is not { Length: > 0 } mapping)
                return exported;

            foreach (var entry in mapping.Split(','))
            {
                var pair = entry.Split(':', 2);
                var from = pair[0].Trim();
                var to = pair.Length > 1 ? pair[1].Trim() : from;
                if (from.Length > 0 && to.Length > 0 && inner.Contains(from))
                    exported.Add(to);
            }

            return exported;
        }
    }
}
