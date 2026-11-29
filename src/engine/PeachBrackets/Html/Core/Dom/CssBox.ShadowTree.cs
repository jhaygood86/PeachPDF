using System.Collections.Generic;

namespace PeachBrackets.Html.Dom
{
    internal partial class CssBox
    {
        /// <summary>The shadow tree attached to this element, or null (the DOM Standard's "shadow root" of the element).</summary>
        internal ShadowRootInfo? ShadowRoot { get => _rare?.ShadowRoot; private set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.ShadowRoot = value; } }

        /// <summary>The shadow root this box is the root box of, or null: set on the box that holds a shadow tree's top-level boxes.</summary>
        internal ShadowRootInfo? OwnedShadowRoot { get => _rare?.OwnedShadowRoot; private set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.OwnedShadowRoot = value; } }

        /// <summary>The shadow tree this box is in (the tree whose style sheets reach it), or null for the document's own tree. A light child of a host is in the host's tree.</summary>
        internal ShadowRootInfo? TreeScope { get => _rare?.TreeScope; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.TreeScope = value; } }

        /// <summary>
        /// The children this box has in the DOM, when they are not its <see cref="Boxes"/>: the light children of a shadow host (the host's boxes are
        /// its shadow tree's) and the fallback content of a slot that has assigned nodes (the slot's boxes are those). Null when the boxes are the children.
        /// </summary>
        internal List<CssBox>? DomChildren { get => _rare?.DomChildren; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.DomChildren = value; } }

        /// <summary>The children a selector or a script sees: <see cref="DomChildren"/>, else the boxes.</summary>
        internal List<CssBox> DomChildrenOrBoxes => _rare?.DomChildren ?? Boxes;

        /// <summary>
        /// The parent this box has in the DOM, when it is not its <see cref="ParentBox"/>: the host of a node assigned to a slot (or left unassigned), the
        /// slot of fallback content that is not shown, the shadow root box of a shadow tree's top-level box.
        /// </summary>
        internal CssBox? DomParentOverride { get => _rare?.DomParentOverride; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.DomParentOverride = value; } }

        /// <summary>The contents of a <c>template</c> element, held beside it as a holder of their own (the DOM's "template contents"), once a script host has set them apart; null otherwise.</summary>
        internal CssBox? TemplateContent { get => _rare?.TemplateContent; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.TemplateContent = value; } }

        /// <summary>The CSS text of the constructed style sheets a script adopted onto this box (a document's root box or a shadow root's), in order; null when none.</summary>
        internal List<string>? AdoptedCss { get => _rare?.AdoptedCss; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.AdoptedCss = value; } }

        /// <summary>The slot this node is assigned to (a node a host has as a light child), or null.</summary>
        internal CssBox? AssignedSlot { get => _rare?.AssignedSlot; set { if (_rare is null) { if (value is null) return; _rare = new BoxRareState(); } _rare.AssignedSlot = value; } }

        /// <summary>Whether this is a <c>slot</c> element of a shadow tree that is attached to a host: it is not a box of its own but where assigned nodes go (<c>display: contents</c>).</summary>
        internal bool IsShadowSlot { get => _rare?.IsShadowSlot ?? false; set { if (_rare is null) { if (!value) return; _rare = new BoxRareState(); } _rare.IsShadowSlot = value; } }

        /// <summary>
        /// Attaches a new, empty shadow tree to this element. The caller checks that the element can host one (<see cref="ShadowRootInfo.CanHost"/>) and has none.
        /// </summary>
        /// <param name="mode">whether script outside the tree can reach it</param>
        /// <returns>the shadow root, whose <see cref="ShadowRootInfo.Root"/> is where the tree's boxes go</returns>
        internal ShadowRootInfo AttachShadowRoot(ShadowRootMode mode)
        {
            var root = new CssBox(null, null);
            var info = new ShadowRootInfo(this, root, mode);
            root.OwnedShadowRoot = info;
            ShadowRoot = info;
            return info;
        }

        /// <summary>
        /// Makes this box's boxes the flat tree's: puts <paramref name="children"/> in place of the boxes it has, each with this box as its parent, without
        /// taking them out of the lists they are in (which are the DOM's).
        /// </summary>
        internal void ReplaceBoxesWithFlatChildren(IEnumerable<CssBox> children)
        {
            Boxes.Clear();
            foreach (var child in children)
            {
                child._parentBox = this;
                Boxes.Add(child);
                NoteAttached(child);
            }
        }

        /// <summary>Takes a box out of the flat tree without ending its place in the DOM.</summary>
        internal void DetachFromFlatTree() => _parentBox = null;

        // A shadow tree is not a child of its host, and once the tree is flat the boxes the DOM keeps out of it are in no box's list: what disposes
        // a box's children must reach both, without disposing a box the flat tree owns a second time.
        private void DisposeShadowTreeState()
        {
            if (_rare?.ShadowRoot is { } shadow)
            {
                if (shadow.Flattened)
                    DisposeUnparented(shadow.Root.Boxes);
                else
                    shadow.Root.Dispose();
            }

            if (_rare?.DomChildren is { } dom)
                DisposeUnparented(dom);

            _rare?.TemplateContent?.Dispose();
        }

        private static void DisposeUnparented(List<CssBox> boxes)
        {
            foreach (var box in boxes)
            {
                if (box._parentBox is null)
                    box.Dispose();
            }
        }
    }
}
