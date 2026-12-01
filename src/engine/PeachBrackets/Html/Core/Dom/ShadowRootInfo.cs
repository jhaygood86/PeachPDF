using System;
using System.Collections.Frozen;
using System.Collections.Generic;

namespace PeachBrackets.Html.Dom
{
    /// <summary>Whether script outside a shadow tree can reach it (DOM Standard, <c>ShadowRootMode</c>).</summary>
    internal enum ShadowRootMode
    {
        /// <summary>The tree is reachable through the host's <c>shadowRoot</c>.</summary>
        Open,

        /// <summary>The host's <c>shadowRoot</c> is null, and events do not reveal the tree's inside.</summary>
        Closed,
    }

    /// <summary>
    /// A shadow tree attached to an element: the DOM model of a shadow root. The host keeps it, and the tree is a box of its own (<see cref="Root"/>, with no
    /// tag and no text, the way a document fragment is) that holds the tree's top-level boxes and is never a child of the host. What the host itself lays out
    /// and what a script sees are two views of one tree (see <c>docs/architecture.md</c>); this is the second view's half.
    /// </summary>
    internal sealed class ShadowRootInfo
    {
        // The elements a shadow root can be attached to (DOM Standard, "valid shadow host name"); a custom element name is the other kind.
        private static readonly FrozenSet<string> HostNames = new[]
        {
            "article", "aside", "blockquote", "body", "div", "footer", "h1", "h2", "h3", "h4", "h5", "h6", "header", "main", "nav", "p", "section", "span",
        }.ToFrozenSet(StringComparer.Ordinal);

        private static readonly FrozenSet<string> ReservedCustomNames = new[]
        {
            "annotation-xml", "color-profile", "font-face", "font-face-src", "font-face-uri", "font-face-format", "font-face-name", "missing-glyph",
        }.ToFrozenSet(StringComparer.Ordinal);

        internal ShadowRootInfo(CssBox host, CssBox root, ShadowRootMode mode)
        {
            Host = host;
            Root = root;
            Mode = mode;
        }

        /// <summary>The element the tree is attached to.</summary>
        internal CssBox Host { get; }

        /// <summary>The shadow root of the DOM this tree was made from, which the same tree is for the elements of that DOM; null for a tree no DOM stands behind.</summary>
        internal PeachBrackets.Dom.ShadowRoot? DomRoot { get; set; }

        /// <summary>The box holding the tree's top-level boxes.</summary>
        internal CssBox Root { get; }

        /// <summary>Whether script outside the tree can reach it.</summary>
        internal ShadowRootMode Mode { get; }

        /// <summary>Whether focusing the host's inside moves the focus to the first focusable part rather than the host.</summary>
        internal bool DelegatesFocus { get; set; }

        /// <summary>Whether cloning the host clones its shadow tree too.</summary>
        internal bool Clonable { get; set; }

        /// <summary>Whether the tree is written out by <c>getHTML</c>.</summary>
        internal bool Serializable { get; set; }

        /// <summary>Whether slottables are assigned by script (<c>slot.assign()</c>) and not by the <c>slot</c> attribute; not supported, but kept as declared.</summary>
        internal bool ManualSlotAssignment { get; set; }

        /// <summary>The style sheets that style the boxes of this tree: the user agent's, and the <c>style</c> and <c>link</c> elements the tree holds. Set while the document is styled.</summary>
        internal CssData? StyleData { get; set; }

        /// <summary>For manual slot assignment: the nodes each slot was given by <c>slot.assign()</c>, in the order given.</summary>
        internal Dictionary<CssBox, List<CssBox>> ManualAssignments { get; } = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether the parser made the root from a <c>template</c> and a script has not taken it since: <c>attachShadow</c> on its host then gives it back (emptied) instead of failing.</summary>
        internal bool Declarative { get; set; }

        /// <summary>Whether the tree has been made part of the flat tree (see <c>ShadowTrees.Flatten</c>): its top-level boxes are then the host's boxes, and the root box only lists them.</summary>
        internal bool Flattened { get; set; }

        /// <summary>Whether this element can have a shadow root attached: an HTML element of the kinds the DOM Standard lists, or an autonomous custom element.</summary>
        internal static bool CanHost(CssBox box)
        {
            if (box.HtmlTag is not { } tag || box.IsWithinForeignContent)
                return false;

            var name = tag.Name.ToLowerInvariant();
            return HostNames.Contains(name) || IsValidCustomElementName(name);
        }

        /// <summary>HTML Standard, "valid custom element name", for the names an HTML parser can make (lower case); the production's code point ranges are checked for the ASCII part only.</summary>
        internal static bool IsValidCustomElementName(string name)
        {
            if (name.Length < 2 || name[0] is < 'a' or > 'z' || ReservedCustomNames.Contains(name))
                return false;

            var hyphen = false;
            foreach (var c in name)
            {
                if (c == '-')
                    hyphen = true;
                else if (c is not ((>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or >= (char)0x80))
                    return false;
            }

            return hyphen;
        }
    }
}
