using System;
using System.Collections.Generic;
using System.Linq;
using PeachBrackets.Css;
using PeachBrackets.Html.Parse;
using PeachBrackets.Html.Utils;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// CSS Logical Properties and Values Level 1's margin/padding/inset/border longhands
    /// (<c>margin-block-start</c>, <c>border-inline-end-color</c>, etc.) - each cascades into its own
    /// field here (set by <c>Utils.CssUtils</c>'s string setters, see <c>PeachBrackets.Css.StyleProperties.Logical</c>
    /// for the Layer A property classes), independently of its physical sibling. These are resolution
    /// scratch space, not part of <c>ComputedStyleAreas</c>'s copy-on-write model: unlike
    /// margin-top/padding-left/etc. (read repeatedly throughout layout), a logical value is read exactly
    /// once, by <see cref="ResolveLogicalProperties"/> (called from <c>DomParser.CascadeApplyStyles</c>
    /// once this box's own <see cref="StyleCarrier.Direction"/>/<see cref="StyleCarrier.WritingMode"/> are resolved),
    /// which writes it into the corresponding physical field via <see cref="LogicalPropertyResolver"/>'s
    /// abstract-to-physical mapping and is never consulted again - matching the plain-field treatment
    /// <see cref="CssBox.BidiLevels"/> and <c>CollapsedBlockStartMargin</c> already use for other per-box,
    /// write-once/read-once cascade facts.
    /// </summary>
    internal abstract partial class StyleCarrier
    {
        internal string? InlineSize { get => _rare is null ? default(string?) : _rare.InlineSize; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.InlineSize = value; } }
        internal string? BlockSize { get => _rare is null ? default(string?) : _rare.BlockSize; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BlockSize = value; } }
        internal string? MinInlineSize { get => _rare is null ? default(string?) : _rare.MinInlineSize; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.MinInlineSize = value; } }
        internal string? MinBlockSize { get => _rare is null ? default(string?) : _rare.MinBlockSize; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.MinBlockSize = value; } }
        internal string? MaxInlineSize { get => _rare is null ? default(string?) : _rare.MaxInlineSize; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.MaxInlineSize = value; } }
        internal string? MaxBlockSize { get => _rare is null ? default(string?) : _rare.MaxBlockSize; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.MaxBlockSize = value; } }

        internal string? MarginBlockStart { get => _rare is null ? default(string?) : _rare.MarginBlockStart; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.MarginBlockStart = value; } }
        internal string? MarginBlockEnd { get => _rare is null ? default(string?) : _rare.MarginBlockEnd; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.MarginBlockEnd = value; } }
        internal string? MarginInlineStart { get => _rare is null ? default(string?) : _rare.MarginInlineStart; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.MarginInlineStart = value; } }
        internal string? MarginInlineEnd { get => _rare is null ? default(string?) : _rare.MarginInlineEnd; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.MarginInlineEnd = value; } }

        internal string? PaddingBlockStart { get => _rare is null ? default(string?) : _rare.PaddingBlockStart; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.PaddingBlockStart = value; } }
        internal string? PaddingBlockEnd { get => _rare is null ? default(string?) : _rare.PaddingBlockEnd; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.PaddingBlockEnd = value; } }
        internal string? PaddingInlineStart { get => _rare is null ? default(string?) : _rare.PaddingInlineStart; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.PaddingInlineStart = value; } }
        internal string? PaddingInlineEnd { get => _rare is null ? default(string?) : _rare.PaddingInlineEnd; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.PaddingInlineEnd = value; } }

        internal string? InsetBlockStart { get => _rare is null ? default(string?) : _rare.InsetBlockStart; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.InsetBlockStart = value; } }
        internal string? InsetBlockEnd { get => _rare is null ? default(string?) : _rare.InsetBlockEnd; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.InsetBlockEnd = value; } }
        internal string? InsetInlineStart { get => _rare is null ? default(string?) : _rare.InsetInlineStart; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.InsetInlineStart = value; } }
        internal string? InsetInlineEnd { get => _rare is null ? default(string?) : _rare.InsetInlineEnd; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.InsetInlineEnd = value; } }

        internal string? BorderBlockStartWidth { get => _rare is null ? default(string?) : _rare.BorderBlockStartWidth; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderBlockStartWidth = value; } }
        internal string? BorderBlockStartStyle { get => _rare is null ? default(string?) : _rare.BorderBlockStartStyle; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderBlockStartStyle = value; } }
        internal string? BorderBlockStartColor { get => _rare is null ? default(string?) : _rare.BorderBlockStartColor; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderBlockStartColor = value; } }
        internal string? BorderBlockEndWidth { get => _rare is null ? default(string?) : _rare.BorderBlockEndWidth; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderBlockEndWidth = value; } }
        internal string? BorderBlockEndStyle { get => _rare is null ? default(string?) : _rare.BorderBlockEndStyle; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderBlockEndStyle = value; } }
        internal string? BorderBlockEndColor { get => _rare is null ? default(string?) : _rare.BorderBlockEndColor; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderBlockEndColor = value; } }
        internal string? BorderInlineStartWidth { get => _rare is null ? default(string?) : _rare.BorderInlineStartWidth; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderInlineStartWidth = value; } }
        internal string? BorderInlineStartStyle { get => _rare is null ? default(string?) : _rare.BorderInlineStartStyle; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderInlineStartStyle = value; } }
        internal string? BorderInlineStartColor { get => _rare is null ? default(string?) : _rare.BorderInlineStartColor; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderInlineStartColor = value; } }
        internal string? BorderInlineEndWidth { get => _rare is null ? default(string?) : _rare.BorderInlineEndWidth; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderInlineEndWidth = value; } }
        internal string? BorderInlineEndStyle { get => _rare is null ? default(string?) : _rare.BorderInlineEndStyle; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderInlineEndStyle = value; } }
        internal string? BorderInlineEndColor { get => _rare is null ? default(string?) : _rare.BorderInlineEndColor; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderInlineEndColor = value; } }

        internal string? CornerStartStartShape { get => _rare is null ? default(string?) : _rare.CornerStartStartShape; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.CornerStartStartShape = value; } }
        internal string? BorderStartStartRadius { get => _rare is null ? default(string?) : _rare.BorderStartStartRadius; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderStartStartRadius = value; } }
        internal string? CornerStartEndShape { get => _rare is null ? default(string?) : _rare.CornerStartEndShape; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.CornerStartEndShape = value; } }
        internal string? BorderStartEndRadius { get => _rare is null ? default(string?) : _rare.BorderStartEndRadius; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderStartEndRadius = value; } }
        internal string? CornerEndStartShape { get => _rare is null ? default(string?) : _rare.CornerEndStartShape; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.CornerEndStartShape = value; } }
        internal string? BorderEndStartRadius { get => _rare is null ? default(string?) : _rare.BorderEndStartRadius; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderEndStartRadius = value; } }
        internal string? CornerEndEndShape { get => _rare is null ? default(string?) : _rare.CornerEndEndShape; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.CornerEndEndShape = value; } }
        internal string? BorderEndEndRadius { get => _rare is null ? default(string?) : _rare.BorderEndEndRadius; set { if (_rare is null) { if (EqualityComparer<string?>.Default.Equals(value, default(string?))) return; _rare = new BoxRareState(); } _rare.BorderEndEndRadius = value; } }

        /// <summary>
        /// Resolves every logical margin/padding/inset/border value cascaded onto this box (any of the
        /// 24 properties above that are non-null) into its physical edge, via
        /// <see cref="LogicalPropertyResolver"/> against this box's own resolved <see cref="Direction"/>/
        /// <see cref="WritingMode"/>. A logical value overwrites the physical longhand on the same edge
        /// unless that physical longhand was applied later in the cascade (CSS Logical Properties 1 §1.1:
        /// the last one written, physical or logical, wins) - see <see cref="LogicalDeclarationOrder"/>.
        /// </summary>
        /// <remarks>
        /// A logical longhand with no recorded order (one written by a path other than
        /// <c>CssUtils.SetPropertyValue</c>) keeps winning, which is the behaviour before order was tracked.
        /// </remarks>
        /// <summary>Whether a logical longhand (size, margin, padding, inset, border or corner) was cascaded onto this box and is still to be, or has been, resolved to its physical property.</summary>
        internal bool HasLogicalProperties =>
            InlineSize is not null || BlockSize is not null || MinInlineSize is not null || MinBlockSize is not null || MaxInlineSize is not null || MaxBlockSize is not null
            || MarginBlockStart is not null || MarginBlockEnd is not null || MarginInlineStart is not null || MarginInlineEnd is not null
            || PaddingBlockStart is not null || PaddingBlockEnd is not null || PaddingInlineStart is not null || PaddingInlineEnd is not null
            || InsetBlockStart is not null || InsetBlockEnd is not null || InsetInlineStart is not null || InsetInlineEnd is not null
            || BorderBlockStartWidth is not null || BorderBlockStartStyle is not null || BorderBlockStartColor is not null
            || BorderBlockEndWidth is not null || BorderBlockEndStyle is not null || BorderBlockEndColor is not null
            || BorderInlineStartWidth is not null || BorderInlineStartStyle is not null || BorderInlineStartColor is not null
            || BorderInlineEndWidth is not null || BorderInlineEndStyle is not null || BorderInlineEndColor is not null
            || CornerStartStartShape is not null || CornerStartEndShape is not null || CornerEndStartShape is not null || CornerEndEndShape is not null
            || BorderStartStartRadius is not null || BorderStartEndRadius is not null || BorderEndStartRadius is not null || BorderEndEndRadius is not null;

        internal void ResolveLogicalProperties()
        {
            if (InlineSize is null && BlockSize is null && MinInlineSize is null && MinBlockSize is null && MaxInlineSize is null && MaxBlockSize is null
                && MarginBlockStart is null && MarginBlockEnd is null && MarginInlineStart is null && MarginInlineEnd is null
                && PaddingBlockStart is null && PaddingBlockEnd is null && PaddingInlineStart is null && PaddingInlineEnd is null
                && InsetBlockStart is null && InsetBlockEnd is null && InsetInlineStart is null && InsetInlineEnd is null
                && BorderBlockStartWidth is null && BorderBlockStartStyle is null && BorderBlockStartColor is null
                && BorderBlockEndWidth is null && BorderBlockEndStyle is null && BorderBlockEndColor is null
                && BorderInlineStartWidth is null && BorderInlineStartStyle is null && BorderInlineStartColor is null
                && BorderInlineEndWidth is null && BorderInlineEndStyle is null && BorderInlineEndColor is null
                && CornerStartStartShape is null && CornerStartEndShape is null && CornerEndStartShape is null && CornerEndEndShape is null
                && BorderStartStartRadius is null && BorderStartEndRadius is null && BorderEndStartRadius is null && BorderEndEndRadius is null)
            {
                return;
            }

            var writingMode = WritingMode.Value;
            var direction = Direction.Value;

            var blockStart = LogicalPropertyResolver.BlockStart(writingMode);
            var blockEnd = LogicalPropertyResolver.BlockEnd(writingMode);
            var inlineStart = LogicalPropertyResolver.InlineStart(writingMode, direction);
            var inlineEnd = LogicalPropertyResolver.InlineEnd(writingMode, direction);

            // css-logical-1 §4: the size of the box's own inline / block axis. The inline axis is horizontal unless the writing mode is vertical.
            var inlineIsHorizontal = inlineStart is PhysicalSide.Left or PhysicalSide.Right;
            if (InlineSize is { } isz) ApplySize(inlineIsHorizontal, "width", "inline-size", isz);
            if (BlockSize is { } bsz) ApplySize(!inlineIsHorizontal, "width", "block-size", bsz);
            if (MinInlineSize is { } minis) ApplySize(inlineIsHorizontal, "min-width", "min-inline-size", minis);
            if (MinBlockSize is { } minbs) ApplySize(!inlineIsHorizontal, "min-width", "min-block-size", minbs);
            if (MaxInlineSize is { } maxis) ApplySize(inlineIsHorizontal, "max-width", "max-inline-size", maxis);
            if (MaxBlockSize is { } maxbs) ApplySize(!inlineIsHorizontal, "max-width", "max-block-size", maxbs);

            if (MarginBlockStart is { } mbs) ApplyMargin(blockStart, mbs, "margin-block-start");
            if (MarginBlockEnd is { } mbe) ApplyMargin(blockEnd, mbe, "margin-block-end");
            if (MarginInlineStart is { } mis) ApplyMargin(inlineStart, mis, "margin-inline-start");
            if (MarginInlineEnd is { } mie) ApplyMargin(inlineEnd, mie, "margin-inline-end");

            if (PaddingBlockStart is { } pbs) ApplyPadding(blockStart, pbs, "padding-block-start");
            if (PaddingBlockEnd is { } pbe) ApplyPadding(blockEnd, pbe, "padding-block-end");
            if (PaddingInlineStart is { } pis) ApplyPadding(inlineStart, pis, "padding-inline-start");
            if (PaddingInlineEnd is { } pie) ApplyPadding(inlineEnd, pie, "padding-inline-end");

            if (InsetBlockStart is { } ibs) ApplyInset(blockStart, ibs, "inset-block-start");
            if (InsetBlockEnd is { } ibe) ApplyInset(blockEnd, ibe, "inset-block-end");
            if (InsetInlineStart is { } iis) ApplyInset(inlineStart, iis, "inset-inline-start");
            if (InsetInlineEnd is { } iie) ApplyInset(inlineEnd, iie, "inset-inline-end");

            if (BorderBlockStartWidth is { } bbsw) ApplyBorderWidth(blockStart, bbsw, "border-block-start-width");
            if (BorderBlockStartStyle is { } bbss) ApplyBorderStyle(blockStart, bbss, "border-block-start-style");
            if (BorderBlockStartColor is { } bbsc) ApplyBorderColor(blockStart, bbsc, "border-block-start-color");
            if (BorderBlockEndWidth is { } bbew) ApplyBorderWidth(blockEnd, bbew, "border-block-end-width");
            if (BorderBlockEndStyle is { } bbes) ApplyBorderStyle(blockEnd, bbes, "border-block-end-style");
            if (BorderBlockEndColor is { } bbec) ApplyBorderColor(blockEnd, bbec, "border-block-end-color");
            if (BorderInlineStartWidth is { } bisw) ApplyBorderWidth(inlineStart, bisw, "border-inline-start-width");
            if (BorderInlineStartStyle is { } biss) ApplyBorderStyle(inlineStart, biss, "border-inline-start-style");
            if (BorderInlineStartColor is { } bisc) ApplyBorderColor(inlineStart, bisc, "border-inline-start-color");
            if (BorderInlineEndWidth is { } biew) ApplyBorderWidth(inlineEnd, biew, "border-inline-end-width");
            if (BorderInlineEndStyle is { } bies) ApplyBorderStyle(inlineEnd, bies, "border-inline-end-style");
            if (BorderInlineEndColor is { } biec) ApplyBorderColor(inlineEnd, biec, "border-inline-end-color");

            // css-borders-4 §3.5/§3.7: a flow-relative corner is the one between its block side and its inline side.
            if (CornerStartStartShape is { } csss) ApplyCornerShape(LogicalPropertyResolver.Corner(blockStart, inlineStart), csss, "corner-start-start-shape");
            if (CornerStartEndShape is { } cses) ApplyCornerShape(LogicalPropertyResolver.Corner(blockStart, inlineEnd), cses, "corner-start-end-shape");
            if (CornerEndStartShape is { } cess) ApplyCornerShape(LogicalPropertyResolver.Corner(blockEnd, inlineStart), cess, "corner-end-start-shape");
            if (CornerEndEndShape is { } cees) ApplyCornerShape(LogicalPropertyResolver.Corner(blockEnd, inlineEnd), cees, "corner-end-end-shape");
            if (BorderStartStartRadius is { } bssr) ApplyCornerRadius(LogicalPropertyResolver.Corner(blockStart, inlineStart), bssr, "border-start-start-radius");
            if (BorderStartEndRadius is { } bser) ApplyCornerRadius(LogicalPropertyResolver.Corner(blockStart, inlineEnd), bser, "border-start-end-radius");
            if (BorderEndStartRadius is { } besr) ApplyCornerRadius(LogicalPropertyResolver.Corner(blockEnd, inlineStart), besr, "border-end-start-radius");
            if (BorderEndEndRadius is { } beer) ApplyCornerRadius(LogicalPropertyResolver.Corner(blockEnd, inlineEnd), beer, "border-end-end-radius");
        }

        /// <summary>
        /// Records that <paramref name="propName"/> was just applied to this box, so
        /// <see cref="ResolveLogicalProperties"/> can tell which of a logical longhand and the physical
        /// longhand on the same edge was declared later. Called by <c>CssUtils.SetPropertyValue</c> for every
        /// declaration in cascade order. A logical longhand is always stamped; a physical one only once the
        /// box has a logical declaration, because one applied before any logical declaration can never
        /// outrank it (an unstamped physical longhand counts as earliest) and almost no box has one.
        /// </summary>
        internal void NoteDeclarationOrder(string propName)
        {
            if (IsLogicalBoxModelName(propName))
            {
                // A declaration deferred for its var() was stamped where it was written (StampDeferredLogicalOrder); applying it later must not move it.
                if (_rare is { KeepLogicalOrder: true }) return;
                _rare ??= new BoxRareState();
                (_rare.LogicalOrder ??= new LogicalDeclarationOrder()).Stamp(propName);
            }
            else if (_rare?.LogicalOrder is { } order && LogicalDeclarationOrder.IsPhysicalEdgeName(propName))
            {
                order.Stamp(propName);
            }
        }

        /// <summary>
        /// Stamps the logical longhands of a declaration whose application is deferred (its value uses <c>var()</c>) at the point in the cascade where
        /// it was written, so a physical declaration written after it still outranks it once it is applied: `p { margin-block: 0 var(--s) }` and
        /// then `.f p { margin: 0 }` leaves the margin 0, as the same rules without the variable do.
        /// </summary>
        internal void StampDeferredLogicalOrder(string propName)
        {
            var names = PropertyFactory.Instance.IsShorthand(propName) ? PropertyFactory.Instance.CreateLonghandsFor(propName).Select(l => l.Name) : [propName];
            foreach (var name in names)
            {
                if (!IsLogicalBoxModelName(name)) continue;
                _rare ??= new BoxRareState();
                (_rare.LogicalOrder ??= new LogicalDeclarationOrder()).Stamp(name);
            }
        }

        /// <summary>Applies the deferred declarations with the stamps they were given when written; see <see cref="StampDeferredLogicalOrder"/>.</summary>
        /// <summary>Takes the logical-property declarations <paramref name="from"/> holds, and the order they were made in, in place of this carrier's own.</summary>
        internal void AdoptLogicalState(StyleCarrier from)
        {
            if (from._rare is null && _rare is null) return;
            _rare ??= new BoxRareState();
            _rare.CopyLogicalFrom(from._rare);
        }

        internal void KeepLogicalDeclarationOrder(bool keep)
        {
            if (!keep && _rare is null) return;
            _rare ??= new BoxRareState();
            _rare.KeepLogicalOrder = keep;
        }

        private static bool IsLogicalBoxModelName(string propName) =>
            propName is "inline-size" or "block-size"
            || propName.Contains("-block-", StringComparison.Ordinal) || propName.Contains("-inline-", StringComparison.Ordinal)
            || propName.StartsWith("corner-start-", StringComparison.Ordinal) || propName.StartsWith("corner-end-", StringComparison.Ordinal)
            || propName.StartsWith("border-start-", StringComparison.Ordinal) || propName.StartsWith("border-end-", StringComparison.Ordinal);

        /// <summary>
        /// Whether the logical longhand <paramref name="logicalName"/> may write the physical edge
        /// <paramref name="side"/>: false only when the physical longhand on that edge was declared after it.
        /// </summary>
        private bool LogicalOutranks(string logicalName, PhysicalSide side)
        {
            if (_rare?.LogicalOrder is not { } order) return true;

            var sideName = side switch
            {
                PhysicalSide.Top => "top",
                PhysicalSide.Right => "right",
                PhysicalSide.Bottom => "bottom",
                _ => "left",
            };

            var physicalName = logicalName switch
            {
                _ when logicalName.StartsWith("margin-", StringComparison.Ordinal) => "margin-" + sideName,
                _ when logicalName.StartsWith("padding-", StringComparison.Ordinal) => "padding-" + sideName,
                _ when logicalName.StartsWith("inset-", StringComparison.Ordinal) => sideName,
                // border-{block|inline}-{start|end}-{width|style|color} -> border-{side}-{width|style|color}
                _ => "border-" + sideName + logicalName.Substring(logicalName.LastIndexOf('-')),
            };

            return order.Of(physicalName) <= order.Of(logicalName);
        }

        private static readonly string[] PhysicalCornerNames = ["top-left", "top-right", "bottom-right", "bottom-left"];

        private void ApplyCornerShape(int corner, string value, string logicalName)
        {
            if (_rare?.LogicalOrder is { } order && order.Of("corner-" + PhysicalCornerNames[corner] + "-shape") > order.Of(logicalName)) return;

            switch (corner)
            {
                case 0: CornerTopLeftShape = value; break;
                case 1: CornerTopRightShape = value; break;
                case 2: CornerBottomRightShape = value; break;
                default: CornerBottomLeftShape = value; break;
            }
        }

        private void ApplyCornerRadius(int corner, string value, string logicalName)
        {
            if (_rare?.LogicalOrder is { } order && order.Of("border-" + PhysicalCornerNames[corner] + "-radius") > order.Of(logicalName)) return;

            switch (corner)
            {
                case 0: BorderTopLeftRadius = value; break;
                case 1: BorderTopRightRadius = value; break;
                case 2: BorderBottomRightRadius = value; break;
                default: BorderBottomLeftRadius = value; break;
            }
        }

        /// <summary>Writes a logical size into the physical width or height (<paramref name="horizontal"/>; <paramref name="widthName"/> names the width
        /// flavor - plain, <c>min-</c> or <c>max-</c> - and its height twin follows from it), unless that physical size was declared later.</summary>
        private void ApplySize(bool horizontal, string widthName, string logicalName, string value)
        {
            var physicalName = horizontal ? widthName : widthName.Replace("width", "height", StringComparison.Ordinal);
            if (_rare?.LogicalOrder is { } order && order.Of(physicalName) > order.Of(logicalName)) return;

            switch (physicalName)
            {
                case "width": Width = value; break;
                case "height": Height = value; break;
                case "min-width": MinWidth = value; break;
                case "min-height": MinHeight = value; break;
                case "max-width": MaxWidth = value; break;
                default: MaxHeight = value; break;
            }
        }

        private void ApplyMargin(PhysicalSide side, string value, string logicalName)
        {
            if (!LogicalOutranks(logicalName, side)) return;

            var parsed = CssKeywordOrValueParser.FromCssText<AutoKeyword, LengthOrCalc>(
                value, Map.AutoKeywords, CssValueParser.TryParseLengthOrCalc, AutoKeyword.Auto);
            switch (side)
            {
                case PhysicalSide.Top: MarginTop = parsed; break;
                case PhysicalSide.Right: MarginRight = parsed; break;
                case PhysicalSide.Bottom: MarginBottom = parsed; break;
                default: MarginLeft = parsed; break;
            }
        }

        private void ApplyPadding(PhysicalSide side, string value, string logicalName)
        {
            if (!LogicalOutranks(logicalName, side)) return;

            switch (side)
            {
                case PhysicalSide.Top: PaddingTop = value; break;
                case PhysicalSide.Right: PaddingRight = value; break;
                case PhysicalSide.Bottom: PaddingBottom = value; break;
                default: PaddingLeft = value; break;
            }
        }

        private void ApplyInset(PhysicalSide side, string value, string logicalName)
        {
            if (!LogicalOutranks(logicalName, side)) return;

            var parsed = CssKeywordOrValueParser.FromCssText<AutoKeyword, LengthOrCalc>(
                value, Map.AutoKeywords, CssValueParser.TryParseLengthOrCalc, AutoKeyword.Auto);
            switch (side)
            {
                case PhysicalSide.Top: Top = parsed; break;
                case PhysicalSide.Right: Right = parsed; break;
                case PhysicalSide.Bottom: Bottom = parsed; break;
                default: Left = parsed; break;
            }
        }

        private void ApplyBorderWidth(PhysicalSide side, string value, string logicalName)
        {
            if (!LogicalOutranks(logicalName, side)) return;

            switch (side)
            {
                case PhysicalSide.Top: BorderTopWidth = value; break;
                case PhysicalSide.Right: BorderRightWidth = value; break;
                case PhysicalSide.Bottom: BorderBottomWidth = value; break;
                default: BorderLeftWidth = value; break;
            }
        }

        private void ApplyBorderStyle(PhysicalSide side, string value, string logicalName)
        {
            if (!LogicalOutranks(logicalName, side)) return;

            var parsed = CssProperty<LineStyle>.FromCssText(value, Map.LineStyles, LineStyle.None);
            switch (side)
            {
                case PhysicalSide.Top: BorderTopStyle = parsed; break;
                case PhysicalSide.Right: BorderRightStyle = parsed; break;
                case PhysicalSide.Bottom: BorderBottomStyle = parsed; break;
                default: BorderLeftStyle = parsed; break;
            }
        }

        private void ApplyBorderColor(PhysicalSide side, string value, string logicalName)
        {
            if (!LogicalOutranks(logicalName, side)) return;

            switch (side)
            {
                case PhysicalSide.Top: BorderTopColor = value; break;
                case PhysicalSide.Right: BorderRightColor = value; break;
                case PhysicalSide.Bottom: BorderBottomColor = value; break;
                default: BorderLeftColor = value; break;
            }
        }
    }
}
