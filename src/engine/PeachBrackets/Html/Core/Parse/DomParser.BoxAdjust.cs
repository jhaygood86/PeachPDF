using PeachBrackets.Css;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Html.Parse
{
    internal sealed partial class DomParser
    {
        /// <summary>
        /// Everything the cascade does to the style an element computed to once its declarations are applied, in order: <see cref="BoxAdjust"/> (blockification, item
        /// normalization, containment, <c>display: contents</c>), the current color, a relative font weight against the parent's, and the declared line-height as an absolute
        /// length (CSS 2.1 §10.8.1) once font-size is final. It reads the box's style and its parent box, and nothing else of the document.
        /// </summary>
        internal static void FinishStyle(CssValueParser valueParser, CssBox box, List<CssBox>? displayContentsShells)
        {
            BoxAdjust(box, displayContentsShells);
            FinishInheritedStyle(valueParser, box);
        }

        /// <summary>
        /// What <see cref="FinishStyle"/> does that a box's children inherit: the current color, a relative font weight and the declared line-height. None of it depends on the box tree.
        /// </summary>
        internal static void FinishInheritedStyle(CssValueParser valueParser, StyleCarrier box)
        {
            CssUtils.ApplyCurrentColor(box, valueParser);
            ResolveRelativeFontWeight(valueParser, box);
            box.ResolveDeclaredLineHeight();
        }

        /// <summary>
        /// Steps 10 to 12 of the cascade, in one place: what box generation makes of the style an element computed to (<see cref="PeachBrackets.Dom.Element.CascadedStyle"/>)
        /// before the box that stands for it is laid out. A <c>-webkit-box</c> style is made standard; an absolutely or fixed positioned box is blockified and its float
        /// computes to <c>none</c> (CSS 2.1 §9.7, CSS Display 3 §2.7); an item of a flex or grid container is blockified and has no float (css-flexbox-1 §4, css-grid-2 §6,
        /// whose container's own display is final by the time its children are reached); a fixed box in a box that layout or paint containment applies to is the
        /// absolute box of that box (css-contain-2 §3.2, §3.4); and <c>display: contents</c> is recorded for the splice that follows the cascade or computed to what a box can be
        /// (CSS Display 3 §2.5).
        /// </summary>
        /// <param name="box">the box, whose style is what the element computed to; it is adjusted in place</param>
        /// <param name="displayContentsShells">where an element with <c>display: contents</c> is recorded, or null when there is nowhere to record it</param>
        private static void BoxAdjust(CssBox box, List<CssBox>? displayContentsShells)
        {
            LegacyBox.Resolve(box);
            BlockifyPositionedBox(box);
            NormalizeFlexOrGridItem(box);
            NormalizeFixedInContainment(box);
            ResolveDisplayContents(box, displayContentsShells);
        }

        /// <summary>
        /// Tags whose <c>display: contents</c> computes to <c>none</c>: replaced elements and form controls,
        /// whose rendering is not entirely controlled by CSS
        /// (<see href="https://www.w3.org/TR/css-display-3/#unbox">CSS Display 3 Appendix B</see>).
        /// <c>button</c>, <c>details</c>, <c>fieldset</c> and <c>legend</c> are deliberately absent: the spec
        /// lets <c>contents</c> simply remove their principal box.
        /// </summary>
        private static readonly FrozenSet<string> DisplayContentsComputesToNoneTags = new[]
        {
            "br", "wbr", "meter", "progress", "canvas", "embed", "object", "audio", "iframe", "img", "video",
            "frame", "frameset", "input", "textarea", "select", "svg", "math"
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        // MathML Core 3.1.3: an element of a formula that is display: contents computes to none, as it takes no part in the formula's layout.
        private static bool InsideFormula(CssBox box)
        {
            if (!box.IsWithinForeignContent)
                return false;

            for (var parent = box.ParentBox; parent is not null; parent = parent.ParentBox)
            {
                if (parent is CssBoxMath)
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Settles a box whose computed <c>display</c> is <c>contents</c> (CSS Display 3 §2.5): an element
        /// Appendix B lists computes to <c>none</c>, the root element to <c>block</c> (§2.8), and any other
        /// element is recorded so <see cref="FlattenDisplayContents"/> can lift its children into its parent
        /// once the passes that need it in the tree have run. A box that is not an element in the document
        /// (a pseudo-element - which has no children to lift, the spec is silent on it, and an inline box
        /// keeps its generated text - or a box cascaded with nowhere to record it) computes to <c>inline</c>.
        /// </summary>
        private static void ResolveDisplayContents(CssBox box, List<CssBox>? shells)
        {
            if (box.Display.Value != DisplayMode.Contents) return;

            if (box is CssBoxImage or CssBoxFrame or CssBoxCanvas or CssBoxSvg or CssBoxMath or CssBoxObject or CssBoxVideo or CssBoxFormField
                || (box.HtmlTag is { } tag && DisplayContentsComputesToNoneTags.Contains(tag.Name))
                || InsideFormula(box))
            {
                box.Display = CssProperty<DisplayMode>.FromValue(Keywords.None, DisplayMode.None);
                return;
            }

            // The root element - the <html> element, or a declarative page's own content root (§2.8 does not
            // care which box the document happens to be rooted at).
            if (box.ParentBox is null || (box.HtmlTag is { } htmlTag && htmlTag.Name.Equals("html", StringComparison.OrdinalIgnoreCase)))
            {
                box.Display = CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block);
                return;
            }

            if (shells is null || box.HtmlTag is null || box.IsPseudoElement)
            {
                box.Display = CssProperty<DisplayMode>.FromValue(Keywords.Inline, DisplayMode.Inline);
                return;
            }

            if (box.IsDisplayContentsShell) return;

            box.IsDisplayContentsShell = true;
            shells.Add(box);
        }

        /// <summary>
        /// Splices every recorded <c>display: contents</c> element's children into its parent
        /// (<see cref="CssBox.LiftDisplayContentsChildren"/>). Not a tree walk: the cascade already visited
        /// every box and recorded these in document order, so the list is iterated <b>in reverse</b> - an
        /// inner shell is lifted into its still-attached outer shell first, which then lifts it along with
        /// its own children. Each lifted child is re-normalized against its new parent: css-flexbox-1 §4 and
        /// css-grid-2 §6 blockify an item by its nearest ancestor "skipping display:contents ancestors", and
        /// the cascade normalized it against the one it had.
        /// </summary>
        internal static void FlattenDisplayContents(IReadOnlyList<CssBox> shells, CssValueParser valueParser)
        {
            for (var i = shells.Count - 1; i >= 0; i--)
            {
                // Already spliced by an earlier splice of the same tree (an IContainer.Html fragment is
                // flattened before it is grafted into the declarative document that lists it here).
                if (shells[i].DisplayContentsLiftedChildren is not null) continue;

                if (shells[i].HtmlTag?.Name.Equals("body", StringComparison.OrdinalIgnoreCase) == true)
                    DropBoxModel(valueParser, shells[i]);

                foreach (var child in shells[i].LiftDisplayContentsChildren())
                {
                    NormalizeFlexOrGridItem(child);

                    // The cascade of the child now would find it under its new parent and make this of it, so this is what it last made (what a restyle compares a new cascade with).
                    child.CascadeResult = child.ComputedStyle;
                }
            }
        }

        private static readonly string[] BoxModelLonghands =
        [
            "border-top-style", "border-right-style", "border-bottom-style", "border-left-style",
            "padding-top", "padding-right", "padding-bottom", "padding-left",
            "border-top-left-radius", "border-top-right-radius", "border-bottom-right-radius", "border-bottom-left-radius"
        ];

        /// <summary>
        /// An element with no box has no border, padding or corner radius. Nothing lays a shell out, but
        /// one thing still paints one: a <c>&lt;body&gt;</c>'s background on the canvas
        /// (<see cref="HtmlContainerInt.CanvasBackgroundBox"/>), whose origin and clip are measured from
        /// those edges - so only that shell is normalized.
        /// </summary>
        private static void DropBoxModel(CssValueParser valueParser, CssBox shell)
        {
            foreach (var name in BoxModelLonghands)
                CssUtils.SetPropertyValue(valueParser, shell, name, name.EndsWith("-style", StringComparison.Ordinal) ? Keywords.None : "0");
        }

        /// <summary>
        /// Runs <see cref="BlockifyPositionedBox"/> over a declaratively built tree: the declarative path never runs the HTML cascade, so step 10 of
        /// it (blockify an absolutely or fixed positioned box and compute its <c>float</c> to <c>none</c>) is applied once its styles are final.
        /// A box flagged <see cref="CssBox.IsFragmentStyled"/> went through a real cascade of its own and is skipped, but its children are visited.
        /// </summary>
        internal static void BlockifyPositionedBoxes(CssBox box)
        {
            if (!box.IsFragmentStyled) BlockifyPositionedBox(box);

            foreach (var child in box.Boxes)
                BlockifyPositionedBoxes(child);
        }

        /// <summary>
        /// Blockifies an absolutely/fixed-positioned box (CSS 2.1 §9.7 / CSS Display 3 §2.7): its inline-level
        /// outer display type is coerced to the block-level equivalent (<c>inline</c>/<c>inline-block</c> →
        /// <c>block</c>, <c>inline-flex</c> → <c>flex</c>, <c>inline-table</c> → <c>table</c>, a table-internal
        /// display such as <c>table-row</c> or <c>table-cell</c> → <c>block</c>), and its <c>float</c> is
        /// computed to <c>none</c> (§9.7, <see cref="ComputeFloatToNone"/>). Only
        /// <c>position: absolute</c>/<c>fixed</c> are handled here; the <c>display</c> of a floated box is also
        /// blockified per spec but is left as-is (PeachPDF's float layout already treats a float block-like, and
        /// changing that is out of scope).
        /// </summary>
        private static void BlockifyPositionedBox(CssBox box)
        {
            if (box.Position.Value is not (PositionMode.Absolute or PositionMode.Fixed)) return;

            // Decided once, from the display the author gave: a second blockification would see the first one's result.
            box.WasBlockLevelBeforeBlockification ??= box.Display.Value is not (DisplayMode.Inline or DisplayMode.InlineBlock or DisplayMode.InlineFlex
                or DisplayMode.InlineGrid or DisplayMode.InlineGridLanes or DisplayMode.InlineTable);

            box.Display = box.Display.Value switch
            {
                // css-display-3 §2.7: a layout-internal display (a table part) blockifies to flow. Left as
                // it was, the box reached the table engine with no table around it, and a cell-less
                // row threw out of LayoutBodyRows.
                DisplayMode.TableRow or DisplayMode.TableRowGroup or DisplayMode.TableHeaderGroup
                    or DisplayMode.TableFooterGroup or DisplayMode.TableCell or DisplayMode.TableColumn
                    or DisplayMode.TableColumnGroup or DisplayMode.TableCaption =>
                    CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block),
                _ => BlockifyInlineLevel(box.Display)
            };

            // CSS 2.1 §9.7: `float` computes to `none` on an absolutely or fixed positioned box. A box that was out of flow by position and
            // still answered "I float" was found by the float scans: the lines beside it were narrowed for a box that takes no room in them
            // (text at x=100 beside an absolutely positioned box with `float: left`, where a browser has x=0; a right float with no insets
            // pushed the text below it), and a page-float value (`float: top`) reserved its height at the top of the page.
            ComputeFloatToNone(box);
        }

        /// <summary>
        /// Computes <c>float</c> to <c>none</c> for a box it has no effect on: an absolutely or fixed positioned box (CSS 2.1 §9.7) or a flex or
        /// grid item (css-flexbox-1 §4). Coerced in the computed style rather than ignored by one reader, because IsFloated/IsPageFloated are read
        /// all over layout - CssLayoutEngine.FloatBox, sibling walks, line-box wrap-around - and a box that is out of the flow for its own
        /// reason and still answers "yes, I float" gets both treatments. Covers every IsFloated/IsPageFloated value
        /// (left/right/inside/outside/inline-start/inline-end/top/bottom/top-bottom/snap) for that reason, not just left/right.
        /// </summary>
        /// <remarks>
        /// <see cref="Floating.Footnote"/> is deliberately not touched: it is not a layout float but the marker <c>DetachFootnoteBodies</c> acts
        /// on after the cascade, replacing the footnote source with its inline call and moving the body to the note area. An absolutely
        /// positioned box is never a footnote source (<c>IsFootnoteSource</c> refuses it), so for one the stored value changes nothing; a flex
        /// or grid item that is a footnote source is the container's item through that call.
        /// </remarks>
        private static void ComputeFloatToNone(CssBox box)
        {
            if (box.IsFloated || box.IsPageFloated)
            {
                box.Float = CssProperty<Floating>.FromValue(Keywords.None, Floating.None);
            }
        }

        /// <summary>
        /// The block-level equivalent of an inline-level <c>display</c> (CSS Display 3 §2.7):
        /// <c>inline</c>/<c>inline-block</c> → <c>block</c>, <c>inline-flex</c> → <c>flex</c>,
        /// <c>inline-grid</c> → <c>grid</c>, <c>inline-table</c> → <c>table</c>; anything else is returned
        /// unchanged. Shared by <see cref="BlockifyPositionedBox"/> and <see cref="NormalizeFlexOrGridItem"/>
        /// so the table lives in one place.
        /// </summary>
        private static CssProperty<DisplayMode> BlockifyInlineLevel(CssProperty<DisplayMode> display) =>
            display.Value switch
            {
                DisplayMode.Inline or DisplayMode.InlineBlock =>
                    CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block),
                DisplayMode.InlineFlex =>
                    CssProperty<DisplayMode>.FromValue(Keywords.Flex, DisplayMode.Flex),
                DisplayMode.InlineGrid =>
                    CssProperty<DisplayMode>.FromValue(Keywords.Grid, DisplayMode.Grid),
                DisplayMode.InlineGridLanes =>
                    CssProperty<DisplayMode>.FromValue(Keywords.GridLanes, DisplayMode.GridLanes),
                DisplayMode.InlineTable =>
                    CssProperty<DisplayMode>.FromValue(Keywords.Table, DisplayMode.Table),
                _ => display
            };

        /// <summary>
        /// Makes a <c>position: fixed</c> box absolute when an ancestor has layout or paint containment applied, since that ancestor is then its containing
        /// block (css-contain-2 §3.2, §3.4) and the engine's absolute placement already resolves against an ancestor. The ancestors' own cascade has finished
        /// by the time this box is reached.
        /// </summary>
        private static void NormalizeFixedInContainment(CssBox box)
        {
            if (box.Position.Value is not PositionMode.Fixed) return;

            for (var ancestor = box.ParentBox; ancestor is not null; ancestor = ancestor.ParentBox)
            {
                if (!DomUtils.AppliesLayoutOrPaintContainment(ancestor)) continue;

                box.SetGeneratedPosition(CssProperty<PositionMode>.FromValue(Keywords.Absolute, PositionMode.Absolute));
                box.FixedInContainment = true;
                return;
            }
        }

        /// <summary>
        /// Brings an in-flow child of a flex or grid container — a flex/grid item — into the shape those
        /// formatting contexts require of one: a blockified <c>display</c>
        /// (<see href="https://www.w3.org/TR/css-display-3/#blockify">CSS Display 3 §2.7</see>, as required
        /// by <see href="https://www.w3.org/TR/css-flexbox-1/#flex-items">css-flexbox-1 §4</see> and
        /// css-grid-2 §6) and no <c>float</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The <c>display</c> half follows css-display-3 §2.7 for every in-flow item: the
        /// <b>layout-internal</b> set (§2.6's table-internal displays) and the inline-level set
        /// (<c>inline</c>/<c>inline-block</c> → <c>block</c>, <c>inline-flex</c> → <c>flex</c>,
        /// <c>inline-grid</c> → <c>grid</c>, <c>inline-table</c> → <c>table</c>, the same arms
        /// <see cref="BlockifyPositionedBox"/> uses). A <c>table-row</c> child of a flex container is not a
        /// table part, it is a flex item, and leaving it as one meant the box was handed to a table engine
        /// that never ran over it — its whole subtree laid out at the origin and its text was silently
        /// dropped. A <c>&lt;tbody style="display:flex"&gt;</c> of ordinary <c>&lt;tr&gt;</c>s rendered
        /// completely blank.
        /// </para>
        /// <para>
        /// Doing this in the cascade rather than at layout time is what makes it stick: the anonymous
        /// block/inline restructuring passes further down <c>GenerateCssTree</c> run afterwards and read
        /// this value.
        /// </para>
        /// <para>
        /// Out-of-flow children are skipped: they are not items at all, and
        /// <see cref="BlockifyPositionedBox"/> has already blockified them for their own reason.
        /// </para>
        /// <para>
        /// A <b>replaced</b> item (<c>&lt;img&gt;</c>, inline <c>&lt;svg&gt;</c>) takes its size from the
        /// phantom word carrying its content, which only reaches the box through inline flow. A
        /// <c>display:block</c> replaced box is normally wrapped in a synthetic block with the replaced box
        /// demoted back to inline (<see cref="CorrectReplacedElementBoxes"/>), which supplies that; as a
        /// flex/grid item the wrapper would become the item and the replaced box a bare inline inside it,
        /// losing the item's own alignment and sizing. So <see cref="CorrectReplacedElementBoxes"/> skips
        /// the wrapper for a direct child of a flex/grid container, and the item stays the replaced box
        /// itself — the shape <c>CssLayoutEngineFlex.PerformLayoutBlockified</c> already measured it in
        /// before the computed value was blockified. Blockifying without that skip regressed six tests
        /// (centred and stretched replaced items, items relocated across a page break).
        /// </para>
        /// </remarks>
        private static void NormalizeFlexOrGridItem(CssBox box)
        {
            if (box.ParentBox is not { } parent) return;

            // The HTML a MathML token holds is blockified as the items of a flex or grid container are: the token's display is a math one (MathML Core 3.1.3, css-display-3 2.7).
            if (!IsFlexOrGridContainer(parent) && !CssBox.IsMathTextIntegrationPoint(parent, box.HtmlTag)) return;

            if (box.Position.Value is PositionMode.Absolute or PositionMode.Fixed) return;

            // A text run is not an element and carries no cascaded display of its own: it stays inline
            // and WrapFlexOrGridTextSequences gathers a contiguous run into one anonymous item. Only a
            // display:contents lift reaches here with one (the cascade never visits a text box).
            if (IsAnonymousTextRun(box)) return;

            box.Display = box.Display.Value switch
            {
                DisplayMode.TableCaption or DisplayMode.TableCell
                    or DisplayMode.TableColumn or DisplayMode.TableColumnGroup
                    or DisplayMode.TableFooterGroup or DisplayMode.TableHeaderGroup
                    or DisplayMode.TableRow or DisplayMode.TableRowGroup =>
                    CssProperty<DisplayMode>.FromValue(Keywords.Block, DisplayMode.Block),
                _ => BlockifyInlineLevel(box.Display)
            };

            // `float` has no effect on a flex/grid item (css-flexbox-1 §4). A box that is an item *and* still answers "yes, I float" got both
            // treatments: the item was collected, then displaced by the float machinery, landing on its own row with a hole beside it (or, for a
            // page-float value, simply dropped - IsPageFloated is folded into IsOutOfFlow the same way IsFloated is, so the item-collection
            // filter excludes it and nothing else lays it out). A footnote source is the container's item through its inline call
            // (DetachFootnoteBodies), which is why Floating.Footnote is left alone.
            ComputeFloatToNone(box);
        }
    }
}
