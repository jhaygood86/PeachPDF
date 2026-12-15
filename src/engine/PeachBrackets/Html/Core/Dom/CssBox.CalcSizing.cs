using System.Collections.Generic;
using System;
using System.Globalization;
using System.Threading.Tasks;
using PeachBrackets.Css;
using PeachBrackets.Html.Parse;
using PeachDrawing.Core;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// <c>calc-size(&lt;basis&gt;, &lt;calc-sum&gt;)</c> on <c>width</c>/<c>height</c> and their min/max (CSS Values 5 §10.8.1).
    /// </summary>
    /// <remarks>
    /// Like <c>stretch</c> (<see cref="ResolveStretchSizes"/>), it is rewritten in place to a plain <c>calc()</c> the first time
    /// layout needs it, so no other code learns about it. A length or percentage basis rewrites at once; an intrinsic keyword
    /// (<c>auto</c>, <c>min-content</c>, <c>max-content</c>, <c>fit-content</c>) has to be measured, which needs the canvas, so the
    /// inline-axis ones are parked (the property reads its neutral value meanwhile) and resolved by <see cref="ResolveCalcSizeWidthsAsync"/>
    /// from <c>CssLayoutEngine.GetBoxWidth</c>. A block-axis keyword basis is the content height, so it is parked too and
    /// resolved by <see cref="ResolveCalcSizeHeights"/> from <c>CssLayoutEngine.ApplyHeight</c> once the content is laid out.
    /// </remarks>
    internal partial class CssBox
    {
        private string? _calcSizeWidth;
        private string? _calcSizeMinWidth;
        private string? _calcSizeMaxWidth;
        private string? _calcSizeHeight;
        private string? _calcSizeMinHeight;
        private string? _calcSizeMaxHeight;

        private bool _heightWasContentKeyword;

        /// <summary>Whether this is a table whose <c>width</c> is <c>min-content</c> (which reads <c>auto</c> once layout has started).</summary>
        internal bool IsMinContentTable { get; private set; }

        // What each size was written as before a layout rewrote it, so the next layout generation starts from what the author wrote (a script that changes what the size is
        // measured against would otherwise find the earlier answer standing as the declared size): the property, the calc-size() text and what replaced it.
        private List<(int Slot, string Source, string Written)>? _calcSizeResolutions;
        private int _calcSizeResolutionGeneration;

        private string GetCalcSizeSlot(int slot) => slot switch { 0 => Width, 1 => MinWidth, 2 => MaxWidth, 3 => Height, 4 => MinHeight, _ => MaxHeight };

        private void SetCalcSizeSlot(int slot, string value)
        {
            switch (slot)
            {
                case 0: Width = value; break;
                case 1: MinWidth = value; break;
                case 2: MaxWidth = value; break;
                case 3: Height = value; break;
                case 4: MinHeight = value; break;
                default: MaxHeight = value; break;
            }
        }

        private void RecordCalcSizeResolution(int slot, string source)
        {
            var generation = HtmlContainer?.LayoutGeneration ?? 0;
            if (_calcSizeResolutions is null || _calcSizeResolutionGeneration != generation)
            {
                // The rewrites of an earlier generation that were not put back (the style changed since) are no longer this box's to restore.
                _calcSizeResolutions = [];
                _calcSizeResolutionGeneration = generation;
            }

            _calcSizeResolutions.RemoveAll(each => each.Slot == slot);
            _calcSizeResolutions.Add((slot, source, GetCalcSizeSlot(slot)));
        }

        private void NoteCalcSizeWritten(int slot)
        {
            if (_calcSizeResolutions is null)
                return;

            for (var i = 0; i < _calcSizeResolutions.Count; i++)
            {
                if (_calcSizeResolutions[i].Slot == slot)
                    _calcSizeResolutions[i] = _calcSizeResolutions[i] with { Written = GetCalcSizeSlot(slot) };
            }
        }

        /// <summary>Puts back the calc-size() sizes an earlier layout generation rewrote, where the box still holds what that wrote.</summary>
        private void RestoreCalcSizes()
        {
            if (_calcSizeResolutions is not { } written)
                return;

            var generation = HtmlContainer?.LayoutGeneration ?? 0;
            if (_calcSizeResolutionGeneration == generation)
                return;

            _calcSizeResolutions = null;
            IsMinContentTable = false;
            foreach (var (slot, source, value) in written)
            {
                if (string.Equals(GetCalcSizeSlot(slot), value, StringComparison.Ordinal))
                    SetCalcSizeSlot(slot, source);
            }
        }

        /// <summary>Whether the box's <c>height</c> is a content keyword or <c>calc-size()</c> - whether it is still waiting to be resolved against the
        /// content or has been, and whatever a layout pass has since left in <c>Height</c>: it reads <c>auto</c> before that, but is not. An item with
        /// it is sized by its content and is not stretched.</summary>
        internal bool HasParkedBlockSize => _calcSizeHeight is not null || _heightWasContentKeyword;

        private static string RewriteCalcSize(string value, string neutral, bool measuredInline, out string? parked)
        {
            parked = null;
            if (!CalcSizeValue.TryParse(value, out var basis, out var expression)) return value;

            if (!CalcSizeValue.IsKeywordBasis(basis)) return CalcSizeValue.Substitute(expression, basis);

            if (measuredInline) parked = value;
            return neutral;
        }

        /// <summary>Rewrites every <c>calc-size()</c> size of this box that needs no measuring; parks the inline-axis keyword ones.</summary>
        internal void ResolveCalcSizes()
        {
            RestoreCalcSizes();
            if (!CalcSizeValue.IsCalcSize(Width) && !CalcSizeValue.IsCalcSize(MinWidth) && !CalcSizeValue.IsCalcSize(MaxWidth)
                && !CalcSizeValue.IsCalcSize(Height) && !CalcSizeValue.IsCalcSize(MinHeight) && !CalcSizeValue.IsCalcSize(MaxHeight))
            {
                return;
            }

            if (CalcSizeValue.IsCalcSize(Width))
            {
                var sourceWidth = Width;

                // A table is laid out by its own engine, which never measures a parked keyword - and needs no measurement for
                // min-content: a table is never narrower than its columns, so a min-content table is one of zero declared width.
                // A table is laid out by its own engine, which never measures a parked keyword - and needs no measurement for
                // min-content: a table is never narrower than its columns, so its engine gives it no space to divide. Width stays
                // `auto`, so a parent sizing itself to the table still measures the table's content.
                IsMinContentTable = DerivedStyle.ActualDisplay is Keywords.Table or Keywords.InlineTable
                    && CalcSizeValue.TryParse(Width, out var basis, out var expression)
                    && basis.Equals("min-content", StringComparison.OrdinalIgnoreCase)
                    && expression.Equals("size", StringComparison.OrdinalIgnoreCase);
                Width = RewriteCalcSize(Width, Keywords.Auto, true, out var parked);
                RecordCalcSizeResolution(0, sourceWidth);
                _calcSizeWidth = parked ?? _calcSizeWidth;
            }

            if (CalcSizeValue.IsCalcSize(MinWidth))
            {
                var sourceMinWidth = MinWidth;
                MinWidth = RewriteCalcSize(MinWidth, "0", true, out var parked);
                RecordCalcSizeResolution(1, sourceMinWidth);
                _calcSizeMinWidth = parked ?? _calcSizeMinWidth;
            }

            if (CalcSizeValue.IsCalcSize(MaxWidth))
            {
                var sourceMaxWidth = MaxWidth;
                MaxWidth = RewriteCalcSize(MaxWidth, Keywords.None, true, out var parked);
                RecordCalcSizeResolution(2, sourceMaxWidth);
                _calcSizeMaxWidth = parked ?? _calcSizeMaxWidth;
            }

            // A block-axis keyword basis is the box's content height, which only exists once its content is laid out:
            // parked here, resolved by ResolveCalcSizeHeights from ApplyHeight in the epilogue.
            if (CalcSizeValue.IsCalcSize(Height))
            {
                var sourceHeight = Height;
                Height = RewriteCalcSize(Height, Keywords.Auto, true, out var parked);
                RecordCalcSizeResolution(3, sourceHeight);
                _calcSizeHeight = parked ?? _calcSizeHeight;
                _heightWasContentKeyword |= parked is not null;
            }

            if (CalcSizeValue.IsCalcSize(MinHeight))
            {
                var sourceMinHeight = MinHeight;
                MinHeight = RewriteCalcSize(MinHeight, "0", true, out var parked);
                RecordCalcSizeResolution(4, sourceMinHeight);
                _calcSizeMinHeight = parked ?? _calcSizeMinHeight;
            }

            if (CalcSizeValue.IsCalcSize(MaxHeight))
            {
                var sourceMaxHeight = MaxHeight;
                MaxHeight = RewriteCalcSize(MaxHeight, Keywords.None, true, out var parked);
                RecordCalcSizeResolution(5, sourceMaxHeight);
                _calcSizeMaxHeight = parked ?? _calcSizeMaxHeight;
            }
        }

        /// <summary>
        /// Resolves the parked block-axis <c>calc-size()</c> sizes against the content height. Runs from <c>CssLayoutEngine.ApplyHeight</c>,
        /// where <c>ActualBottom</c> is still the content-driven bottom because the declared heights were neutral during layout.
        /// All four keywords give the same block size: the box's auto height.
        /// </summary>
        internal void ResolveCalcSizeHeights()
        {
            if (_calcSizeHeight is null && _calcSizeMinHeight is null && _calcSizeMaxHeight is null) return;

            var (height, minHeight, maxHeight) = (_calcSizeHeight, _calcSizeMinHeight, _calcSizeMaxHeight);
            _calcSizeHeight = _calcSizeMinHeight = _calcSizeMaxHeight = null;

            var unitsPerPoint = HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
            var content = Math.Max(0, ActualBottom - Location.Y - ActualBoxSizeIncludedHeight) / unitsPerPoint;
            var sizeText = content.ToString("F4", CultureInfo.InvariantCulture) + "pt";

            string Resolve(string calcSize)
            {
                CalcSizeValue.TryParse(calcSize, out _, out var expression);
                return CalcSizeValue.Substitute(expression, sizeText);
            }

            if (height is not null) { Height = Resolve(height); NoteCalcSizeWritten(3); }
            if (minHeight is not null) { MinHeight = Resolve(minHeight); NoteCalcSizeWritten(4); }
            if (maxHeight is not null) { MaxHeight = Resolve(maxHeight); NoteCalcSizeWritten(5); }
        }

        /// <summary>Resolves the parked inline-axis <c>calc-size()</c> sizes by measuring their keyword basis.</summary>
        internal async ValueTask ResolveCalcSizeWidthsAsync(Canvas g, double? blockTop)
        {
            if (_calcSizeWidth is null && _calcSizeMinWidth is null && _calcSizeMaxWidth is null) return;

            var (width, minWidth, maxWidth) = (_calcSizeWidth, _calcSizeMinWidth, _calcSizeMaxWidth);
            _calcSizeWidth = _calcSizeMinWidth = _calcSizeMaxWidth = null;

            // What `auto` gives this box: its width with none of the declared sizes in play.
            var declared = (Width, MinWidth, MaxWidth);
            Width = Keywords.Auto;
            MinWidth = "0";
            MaxWidth = Keywords.None;
            double autoWidth;
            try
            {
                autoWidth = await CssLayoutEngine.GetBoxWidth(g, this, blockTop);
            }
            finally
            {
                (Width, MinWidth, MaxWidth) = declared;
            }

            var included = ActualBoxSizeIncludedWidth;
            var unitsPerPoint = HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;

            async ValueTask<string> Resolve(string calcSize)
            {
                CalcSizeValue.TryParse(calcSize, out var basis, out var expression);

                double size;
                if (basis.Equals("min-content", StringComparison.OrdinalIgnoreCase))
                {
                    size = await CssLayoutEngine.GetMinContentWidth(g, this) - included;
                }
                else if (basis.Equals("max-content", StringComparison.OrdinalIgnoreCase))
                {
                    size = await CssLayoutEngine.GetMaxContentWidth(g, this) - included;
                }
                else if (basis.Equals("fit-content", StringComparison.OrdinalIgnoreCase))
                {
                    var min = await CssLayoutEngine.GetMinContentWidth(g, this);
                    var max = await CssLayoutEngine.GetMaxContentWidth(g, this);
                    size = Math.Min(max, Math.Max(min, autoWidth + included)) - included;
                }
                else
                {
                    size = autoWidth;
                }

                var points = Math.Max(0, size) / unitsPerPoint;
                return CalcSizeValue.Substitute(expression, points.ToString("F4", CultureInfo.InvariantCulture) + "pt");
            }

            if (width is not null) { Width = await Resolve(width); NoteCalcSizeWritten(0); }
            if (minWidth is not null) { MinWidth = await Resolve(minWidth); NoteCalcSizeWritten(1); }
            if (maxWidth is not null) { MaxWidth = await Resolve(maxWidth); NoteCalcSizeWritten(2); }
        }
    }
}
