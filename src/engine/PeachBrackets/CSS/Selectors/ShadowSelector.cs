using System.Collections.Generic;

namespace PeachBrackets.Css
{
    /// <summary>Which of the selectors that name a shadow tree's boundary a <see cref="ShadowSelector"/> is (CSS Scoping 1).</summary>
    internal enum ShadowSelectorKind
    {
        /// <summary><c>:host</c> and <c>:host(S)</c>: the shadow host, from a style sheet of its own shadow tree.</summary>
        Host,

        /// <summary><c>:host-context(S)</c>: the shadow host, when it or an ancestor of it matches S.</summary>
        HostContext,

        /// <summary><c>::slotted(S)</c>: an element assigned to a slot, from a style sheet of the shadow tree the slot is in.</summary>
        Slotted,

        /// <summary><c>::part(name...)</c>: an element of a shadow tree that names the parts, from a style sheet of the tree the host is in.</summary>
        Part,
    }

    /// <summary>
    /// A selector that reaches across a shadow tree's boundary: <c>:host</c>, <c>:host()</c>, <c>:host-context()</c>, <c>::slotted()</c> and <c>::part()</c>. What each
    /// matches depends on which tree the style sheet it is in belongs to, so it is answered by <c>CssData.DoesSelectorMatch</c> with that tree at hand, and a
    /// document's own <c>:host</c> matches nothing.
    /// </summary>
    internal sealed class ShadowSelector : SelectorBase
    {
        private ShadowSelector(ShadowSelectorKind kind, ISelector? inner, IReadOnlyList<string>? parts, Priority specificity, string text) : base(specificity, text)
        {
            Kind = kind;
            Inner = inner;
            Parts = parts ?? [];
        }

        public ShadowSelectorKind Kind { get; }

        /// <summary>The selector in the parentheses of <c>:host(S)</c>, <c>:host-context(S)</c> or <c>::slotted(S)</c>; null for <c>:host</c> and <c>::part()</c>.</summary>
        public ISelector? Inner { get; }

        /// <summary>The part names of <c>::part()</c>.</summary>
        public IReadOnlyList<string> Parts { get; }

        /// <summary><c>:host</c>, or <c>:host(S)</c> given S.</summary>
        public static ISelector Host(ISelector? inner) => new ShadowSelector(
            ShadowSelectorKind.Host, inner, null,
            inner is null ? Priority.OneClass : Priority.OneClass + inner.Specificity,
            inner is null ? ":host" : ":host(" + inner.Text + ")");

        /// <summary><c>:host-context(S)</c>.</summary>
        public static ISelector HostContext(ISelector inner) => new ShadowSelector(
            ShadowSelectorKind.HostContext, inner, null, Priority.OneClass + inner.Specificity, ":host-context(" + inner.Text + ")");

        /// <summary><c>::slotted(S)</c>.</summary>
        public static ISelector Slotted(ISelector inner) => new ShadowSelector(
            ShadowSelectorKind.Slotted, inner, null, Priority.OneTag + inner.Specificity, "::slotted(" + inner.Text + ")");

        /// <summary><c>::part(name...)</c>.</summary>
        public static ISelector Part(IReadOnlyList<string> names) => new ShadowSelector(
            ShadowSelectorKind.Part, null, names, Priority.OneTag, "::part(" + string.Join(' ', names) + ")");
    }
}
