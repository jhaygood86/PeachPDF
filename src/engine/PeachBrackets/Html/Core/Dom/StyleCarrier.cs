using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachDrawing.Text.Unicode;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using PeachBrackets.Html.Parse;

namespace PeachBrackets.Html.Dom
{
    /// <summary>
    /// What holds the properties the cascade writes: the style an element computes to (<see cref="Dom.ComputedStyle"/>), through the same accessors for every property.
    /// The accessors are generated from <c>css-properties.json</c> into this class (<c>StylePropertiesEmitter</c>); <see cref="CssBox"/> is a carrier whose style is the one its box
    /// is laid out by, and a builder that holds the style of an element alone is another, which is what lets the cascade be run for an element without a box.
    /// </summary>
    internal abstract partial class StyleCarrier
    {
        /// <summary>The state only an unusual carrier has (see <see cref="BoxRareState"/>), null for the rest: the logical longhands among it.</summary>
        protected BoxRareState? _rare;

        /// <summary>The CSS properties held. Immutable areas, shared with every carrier that has the same value (see <see cref="Dom.ComputedStyle"/>).</summary>
        protected ComputedStyle _computedStyle = ComputedStyle.Default;

        /// <summary>The CSS properties cascaded onto this carrier. See <see cref="Dom.ComputedStyle"/>.</summary>
        internal ComputedStyle ComputedStyle => _computedStyle;

        /// <summary>
        /// Puts every property back to its initial value by re-pointing at the shared <see cref="Dom.ComputedStyle.Default"/>, which <i>is</i> the all-initial state.
        /// </summary>
        /// <remarks>
        /// The cascade's defaulting step (CSS Cascade 4 §2.1) otherwise re-parses the whole initial-value table one property at a time for any carrier that has already been
        /// touched. Every area is copy-on-write, so sharing the singleton is safe and the first later write forks it - the same thing a never-touched carrier already does.
        /// </remarks>
        internal void ResetComputedStyleToInitial() => _computedStyle = ComputedStyle.Default;

        /// <summary>Takes <paramref name="style"/> as this carrier's whole computed style: it is immutable, so carriers can hold the same instance.</summary>
        internal void AdoptComputedStyle(ComputedStyle style) => _computedStyle = style;

        /// <summary>
        /// Specified (not var()-resolved) values of this box's CSS custom properties (--foo), keyed by
        /// their case-sensitive name. Null when no custom property has been declared or inherited.
        /// </summary>
        public Dictionary<string, string>? CustomProperties
        {
            get => _computedStyle.CustomProperties;
            set => _computedStyle = _computedStyle.SetPropertyValue(_computedStyle.CustomProperties, value, static (s, v) => s with { CustomProperties = v });
        }

        // The dictionary this box made for itself and may change in place; any other (inherited, adopted with a style, assigned) is another box's to read only.
        private Dictionary<string, string>? _ownedCustomProperties;

        /// <summary>
        /// The custom properties of this box as a dictionary it may change: its own when it made one, else a copy of what it holds (inherited custom properties are the
        /// parent's dictionary, shared by every box under it that declares none). Call it only to write.
        /// </summary>
        /// <summary>
        /// Takes the set of custom properties this box has as one that is shared with every box that has the same (see <c>HtmlContainerInt.InternCustomProperties</c>): from here on it
        /// is no box's to change, and a write copies it.
        /// </summary>
        internal void ShareCustomProperties()
        {
            if (_computedStyle.CustomProperties is not { Count: > 0 } own || HtmlContainer is not { } container)
                return;

            _ownedCustomProperties = null;
            var shared = container.InternCustomProperties(own);
            if (!ReferenceEquals(shared, own))
                CustomProperties = shared;
        }

        internal Dictionary<string, string> CustomPropertiesForWrite()
        {
            var current = _computedStyle.CustomProperties;
            if (current is not null && ReferenceEquals(current, _ownedCustomProperties))
                return current;

            var copy = current is null ? [] : new Dictionary<string, string>(current);
            CustomProperties = copy;
            _ownedCustomProperties = copy;
            return copy;
        }




        /// <summary>The container the document is in (its resource loading, its color scheme), or null when the carrier is in none.</summary>
        public abstract HtmlContainerInt? HtmlContainer { get; set; }




        /// <summary>
        /// Set when a <c>line-height</c> declaration was applied to this box during the cascade, so
        /// <see cref="ResolveDeclaredLineHeight"/> knows the stored value was declared HERE (and must be made
        /// absolute) rather than inherited (already absolute, or a bare number).
        /// </summary>
        internal bool LineHeightDeclared { get; set; }

        /// <summary>
        /// CSS 2.1 §10.8.1 / CSS Values 4 §6.1.1: a <c>line-height</c> that is a length, percentage or <c>calc()</c> computes
        /// to an absolute length AT THE DECLARING ELEMENT, and descendants inherit that length; only a unitless number is
        /// inherited as a number. Left as authored text, every inheriting descendant would re-resolve <c>1.5em</c> against its
        /// own font size, and a <c>calc(1lh + 8px)</c> would add its 8px once per generation. <c>lh</c> in the property means
        /// the parent's line-height (<see cref="DerivedStyle.ResolveLineHeightAtDeclaration"/>).
        /// </summary>
        internal void ResolveDeclaredLineHeight()
        {
            if (!LineHeightDeclared) return;
            LineHeightDeclared = false;

            if (LineHeight.Value.Value is not { } specified) return;
            if (specified.LengthOrCalc is not { } lengthOrCalc) return;
            if (!lengthOrCalc.IsCalc && lengthOrCalc.Length!.Value.IsAbsolute) return;

            // The result is in the container's inflated layout space; the "pt" it is re-parsed as gets the PixelsPerPoint
            // catch-up multiply back, so divide it out here (see NoEms).
            var pixelsPerPoint = HtmlContainer?.RenderContext?.LayoutUnitsPerPoint ?? 1.0;
            var points = Math.Max(0, DerivedStyle.ResolveLineHeightAtDeclaration(specified)) / pixelsPerPoint;
            LineHeight = global::PeachBrackets.Css.CssKeywordOrValueParser.FromCssText<NormalKeyword, LengthOrUnitless>(
                $"{points.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)}pt",
                Map.NormalKeywords, CssValueParser.TryParseLengthOrUnitless, NormalKeyword.Normal);
        }


        /// <summary>The values derived from this carrier's style (the actual font, the lengths resolved against it).</summary>
        internal abstract DerivedStyle DerivedStyle { get; }

        /// <summary>The carrier whose style this one inherits from, or null for the root.</summary>
        internal abstract StyleCarrier? ParentCarrier { get; }

        /// <summary>The element this style is of, as the selector and <c>var()</c> code see an element: its attributes, its place among its siblings, its custom properties.</summary>
        /// <summary>
        /// Inherits inheritable values from parent (or, when <paramref name="everything"/> is true, every
        /// value this method knows about - used only for a structural duplicate of the SAME source box,
        /// e.g. <see cref="CssProxyBox"/>'s repeated header/footer clone or an inline/block split, never
        /// real ancestor→descendant inheritance).
        /// </summary>
        /// <param name="box">Box to inherit the properties from; defaults to <see cref="ParentCarrier"/>.</param>
        /// <param name="everything">Set to true to inherit all CSS properties instead of only the inheritables.</param>
        internal void InheritStyle(StyleCarrier? box = null, bool everything = false)
        {
            var p = box ?? ParentCarrier;
            if (p == null) return;

            var parentStyle = p.ComputedStyle;
            var cache = HtmlContainer?.StyleTransitions;

            // Custom properties are inherited by default. Shared by reference, and copied by the first write a box makes (CustomPropertiesForWrite), so a child's local
            // override never mutates the parent's or a sibling's dictionary. A property registered via @property with
            // `inherits: false` is the exception (CSS Properties & Values API §2.1): it does NOT inherit - the
            // child instead resolves it to its registered initial-value (via the var resolver), so it is
            // dropped from the inherited copy here.
            Dictionary<string, string>? customProperties;
            if (parentStyle.CustomProperties is { Count: > 0 } parentCustom)
            {
                var registered = p.HtmlContainer?.RegisteredProperties;
                if (registered is { Count: > 0 })
                {
                    Dictionary<string, string>? copy = null;
                    foreach (var (customName, customValue) in parentCustom)
                    {
                        if (registered.TryGetValue(customName, out var reg) && !reg.Inherits) continue;
                        (copy ??= [with(parentCustom.Count)])[customName] = customValue;
                    }
                    customProperties = copy;
                }
                else
                {
                    // Handed down by reference: the dictionary is never changed in place once a child can hold it (CustomPropertiesForWrite makes a copy first), so a subtree
                    // that declares nothing holds the one instance, and the style of two such elements can be told equal by that.
                    customProperties = parentCustom;
                }
            }
            else
            {
                customProperties = null;
            }

            // Every area below (Font/Text/Table/List/Pagination) is 100% inheritable - every property it
            // holds is one CssBox.InheritStyle used to copy individually here. Adopting the parent's area
            // instance directly by reference (instead of cloning this box's own area one property at a
            // time) is safe precisely because every area is copy-on-write: the parent's instance is never
            // mutated after being handed down, so sharing it costs nothing and a whole subtree that never
            // overrides anything in an area ends up with every box's copy of it ReferenceEquals the same
            // object. When this box's own area already equals the parent's (the common case), this is a
            // total no-op at both levels - no clone, no new reference even assigned.
            _computedStyle = _computedStyle.SetPropertyValue(_computedStyle.CustomProperties, customProperties, static (s, v) => s with { CustomProperties = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Font, parentStyle.Font, static (s, a) => s with { Font = a });
            var unicodeBidiBeforeInherit = _computedStyle.Text.UnicodeBidi;
            var verticalAlignBeforeInherit = _computedStyle.Text.VerticalAlign;
            var textOverflowBeforeInherit = _computedStyle.Text.TextOverflow;
            var lineClampBeforeInherit = _computedStyle.Text.LineClamp;
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Text, parentStyle.Text, static (s, a) => s with { Text = a });
            if (!everything)
            {
                // unicode-bidi, vertical-align, text-overflow and line-clamp are the properties in this
                // otherwise-100%-inherited area that are CSS-spec Inherited: no (CSS Overflow 4 marks both
                // of line-clamp's longhands, max-lines and continue, Inherited: no) - the whole-area
                // adoption just above unconditionally copied all four from the parent anyway (that's the
                // whole point of adopting the area by reference), so put this box's own pre-inherit values
                // (already defaulted to initial, or set by an earlier cascade phase) back. The
                // `everything: true` path deliberately skips this and keeps the adopted values, since that
                // path is a structural duplicate of the same source element (CssProxyBox's repeated
                // header/footer, DomParser's inline/block split) which needs the source's own resolved
                // value even though it isn't a real ancestor-descendant inheritance case - unlike
                // box-sizing's analogous everything-branch exception below, no separate explicit copy is
                // needed here for `everything: true`, since skipping this restore already leaves all four
                // properties equal to the whole-adopted parentStyle.Text for the rest of the method.
                // Routed through SetPropertyValue (not a bare `with`, which always allocates) so the common
                // case - this box's own value already matches what the parent just handed down - stays a
                // total no-op, preserving the "whole unchanged subtree shares one Text instance" guarantee.
                var textArea = _computedStyle.Text;
                var restoredTextArea = textArea
                    .SetPropertyValueShared(cache, textArea.UnicodeBidi, unicodeBidiBeforeInherit, static (a, v) => a with { UnicodeBidi = v })
                    .SetPropertyValueShared(cache, textArea.VerticalAlign, verticalAlignBeforeInherit, static (a, v) => a with { VerticalAlign = v })
                    .SetPropertyValueShared(cache, textArea.TextOverflow, textOverflowBeforeInherit, static (a, v) => a with { TextOverflow = v })
                    .SetPropertyValueShared(cache, textArea.LineClamp, lineClampBeforeInherit, static (a, v) => a with { LineClamp = v });
                _computedStyle = _computedStyle.AdoptAreaShared(cache, textArea, restoredTextArea, static (s, a) => s with { Text = a });
            }
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Table, parentStyle.Table, static (s, a) => s with { Table = a });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.List, parentStyle.List, static (s, a) => s with { List = a });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Pagination, parentStyle.Pagination, static (s, a) => s with { Pagination = a });

            // `quotes` (CSS 2.1 §12.3.1) is the one Inherited: true property in GeneratedContentArea -
            // every sibling there (content, counter-reset/-increment/-set, string-set, bookmark-*, the
            // PDF-output extensions) is Inherited: false, so this area can't be whole-adopted the way
            // Font/Text/Table/List/Pagination are above; copy just this one property instead, matching
            // the individual-property style the `everything`-only areas below use. Without this, a
            // `q::before`/`::after` pseudo-element (InheritStyle's other caller, via CssData's
            // pseudo-element synthesis) - the only place open-quote/close-quote's `quotes` value is ever
            // actually consulted - would never see an ancestor's non-default `quotes` declaration.
            var inheritedGeneratedContent = _computedStyle.GeneratedContent;
            inheritedGeneratedContent = inheritedGeneratedContent.SetPropertyValueShared(cache, inheritedGeneratedContent.Quotes, parentStyle.GeneratedContent.Quotes, static (a, v) => a with { Quotes = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.GeneratedContent, inheritedGeneratedContent, static (s, a) => s with { GeneratedContent = a });

            // `image-rendering` and `image-orientation` are the Inherited: true properties in BackgroundArea (the rest are box-local), so, like
            // `quotes` above, it is copied on its own rather than by adopting the whole area.
            var inheritedBackground = _computedStyle.Background;
            inheritedBackground = inheritedBackground.SetPropertyValueShared(cache, inheritedBackground.ImageRendering, parentStyle.Background.ImageRendering, static (a, v) => a with { ImageRendering = v });
            inheritedBackground = inheritedBackground.SetPropertyValueShared(cache, inheritedBackground.ImageOrientation, parentStyle.Background.ImageOrientation, static (a, v) => a with { ImageOrientation = v });
            inheritedBackground = inheritedBackground.SetPropertyValueShared(cache, inheritedBackground.ImageResolution, parentStyle.Background.ImageResolution, static (a, v) => a with { ImageResolution = v });
            inheritedBackground = inheritedBackground.SetPropertyValueShared(cache, inheritedBackground.ColorScheme, parentStyle.Background.ColorScheme, static (a, v) => a with { ColorScheme = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Background, inheritedBackground, static (s, a) => s with { Background = a });

            // The invalidations these bypass (border/padding/opacity/transform/color/font-palette caches)
            // are intentionally skipped here - every value copied above either has no such cache, or (for
            // PaintColor, FontPalette) is safe to leave stale since a fresh box's DerivedStyle cache starts
            // empty and this method only ever runs before anything else has read from it.
            if (!everything) return;

            // Unlike the "always" section above, none of these areas are adopted whole-by-reference: each
            // is a mix of properties this list covers and properties it doesn't (e.g. Background is
            // missing BackgroundSize, Border is missing BoxShadow - pre-existing, deliberately preserved
            // gaps in this exact list, confirmed by the previous refactor's review), so adopting a whole
            // area here would silently copy properties "everything" has never covered. Each property is
            // still routed through its owning area's own two-level copy-on-write, just individually.
            var background = _computedStyle.Background;
            background = background
                .SetPropertyValueShared(cache, background.BackgroundColor, parentStyle.Background.BackgroundColor, static (a, v) => a with { BackgroundColor = v })
                .SetPropertyValueShared(cache, background.BackgroundImages, parentStyle.Background.BackgroundImages, static (a, v) => a with { BackgroundImages = v })
                .SetPropertyValueShared(cache, background.BackgroundPosition, parentStyle.Background.BackgroundPosition, static (a, v) => a with { BackgroundPosition = v })
                .SetPropertyValueShared(cache, background.BackgroundRepeat, parentStyle.Background.BackgroundRepeat, static (a, v) => a with { BackgroundRepeat = v })
                .SetPropertyValueShared(cache, background.BackgroundOrigin, parentStyle.Background.BackgroundOrigin, static (a, v) => a with { BackgroundOrigin = v })
                .SetPropertyValueShared(cache, background.BackgroundClip, parentStyle.Background.BackgroundClip, static (a, v) => a with { BackgroundClip = v })
                .SetPropertyValueShared(cache, background.BackgroundBlendMode, parentStyle.Background.BackgroundBlendMode, static (a, v) => a with { BackgroundBlendMode = v })
                .SetPropertyValueShared(cache, background.BackgroundAttachment, parentStyle.Background.BackgroundAttachment, static (a, v) => a with { BackgroundAttachment = v })
                .SetPropertyValueShared(cache, background.ObjectFit, parentStyle.Background.ObjectFit, static (a, v) => a with { ObjectFit = v })
                .SetPropertyValueShared(cache, background.ObjectPosition, parentStyle.Background.ObjectPosition, static (a, v) => a with { ObjectPosition = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Background, background, static (s, a) => s with { Background = a });

            var border = _computedStyle.Border;
            border = border
                .SetPropertyValueShared(cache, border.BorderTopWidth, parentStyle.Border.BorderTopWidth, static (a, v) => a with { BorderTopWidth = v })
                .SetPropertyValueShared(cache, border.BorderRightWidth, parentStyle.Border.BorderRightWidth, static (a, v) => a with { BorderRightWidth = v })
                .SetPropertyValueShared(cache, border.BorderBottomWidth, parentStyle.Border.BorderBottomWidth, static (a, v) => a with { BorderBottomWidth = v })
                .SetPropertyValueShared(cache, border.BorderLeftWidth, parentStyle.Border.BorderLeftWidth, static (a, v) => a with { BorderLeftWidth = v })
                .SetPropertyValueShared(cache, border.BorderTopColor, parentStyle.Border.BorderTopColor, static (a, v) => a with { BorderTopColor = v })
                .SetPropertyValueShared(cache, border.BorderRightColor, parentStyle.Border.BorderRightColor, static (a, v) => a with { BorderRightColor = v })
                .SetPropertyValueShared(cache, border.BorderBottomColor, parentStyle.Border.BorderBottomColor, static (a, v) => a with { BorderBottomColor = v })
                .SetPropertyValueShared(cache, border.BorderLeftColor, parentStyle.Border.BorderLeftColor, static (a, v) => a with { BorderLeftColor = v })
                .SetPropertyValueShared(cache, border.BorderTopStyle, parentStyle.Border.BorderTopStyle, static (a, v) => a with { BorderTopStyle = v })
                .SetPropertyValueShared(cache, border.BorderRightStyle, parentStyle.Border.BorderRightStyle, static (a, v) => a with { BorderRightStyle = v })
                .SetPropertyValueShared(cache, border.BorderBottomStyle, parentStyle.Border.BorderBottomStyle, static (a, v) => a with { BorderBottomStyle = v })
                .SetPropertyValueShared(cache, border.BorderLeftStyle, parentStyle.Border.BorderLeftStyle, static (a, v) => a with { BorderLeftStyle = v })
                .SetPropertyValueShared(cache, border.BorderTopLeftRadius, parentStyle.Border.BorderTopLeftRadius, static (a, v) => a with { BorderTopLeftRadius = v })
                .SetPropertyValueShared(cache, border.BorderTopRightRadius, parentStyle.Border.BorderTopRightRadius, static (a, v) => a with { BorderTopRightRadius = v })
                .SetPropertyValueShared(cache, border.BorderBottomRightRadius, parentStyle.Border.BorderBottomRightRadius, static (a, v) => a with { BorderBottomRightRadius = v })
                .SetPropertyValueShared(cache, border.BorderBottomLeftRadius, parentStyle.Border.BorderBottomLeftRadius, static (a, v) => a with { BorderBottomLeftRadius = v })
                .SetPropertyValueShared(cache, border.CornerTopLeftShape, parentStyle.Border.CornerTopLeftShape, static (a, v) => a with { CornerTopLeftShape = v })
                .SetPropertyValueShared(cache, border.CornerTopRightShape, parentStyle.Border.CornerTopRightShape, static (a, v) => a with { CornerTopRightShape = v })
                .SetPropertyValueShared(cache, border.CornerBottomRightShape, parentStyle.Border.CornerBottomRightShape, static (a, v) => a with { CornerBottomRightShape = v })
                .SetPropertyValueShared(cache, border.CornerBottomLeftShape, parentStyle.Border.CornerBottomLeftShape, static (a, v) => a with { CornerBottomLeftShape = v })
                // The outline is the element's too (CSS UI 4 §3 draws it around every fragment of the
                // element), so a split piece or a repeated header clone has to carry it. Without these a
                // <span> split around a block child drew no outline on either half.
                .SetPropertyValueShared(cache, border.OutlineColor, parentStyle.Border.OutlineColor, static (a, v) => a with { OutlineColor = v })
                .SetPropertyValueShared(cache, border.OutlineStyle, parentStyle.Border.OutlineStyle, static (a, v) => a with { OutlineStyle = v })
                .SetPropertyValueShared(cache, border.OutlineWidth, parentStyle.Border.OutlineWidth, static (a, v) => a with { OutlineWidth = v })
                .SetPropertyValueShared(cache, border.OutlineOffset, parentStyle.Border.OutlineOffset, static (a, v) => a with { OutlineOffset = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Border, border, static (s, a) => s with { Border = a });

            var visualEffects = _computedStyle.VisualEffects;
            visualEffects = visualEffects
                .SetPropertyValueShared(cache, visualEffects.Transform, parentStyle.VisualEffects.Transform, static (a, v) => a with { Transform = v })
                .SetPropertyValueShared(cache, visualEffects.Translate, parentStyle.VisualEffects.Translate, static (a, v) => a with { Translate = v })
                .SetPropertyValueShared(cache, visualEffects.Rotate, parentStyle.VisualEffects.Rotate, static (a, v) => a with { Rotate = v })
                .SetPropertyValueShared(cache, visualEffects.Scale, parentStyle.VisualEffects.Scale, static (a, v) => a with { Scale = v })
                .SetPropertyValueShared(cache, visualEffects.TransformOrigin, parentStyle.VisualEffects.TransformOrigin, static (a, v) => a with { TransformOrigin = v })
                .SetPropertyValueShared(cache, visualEffects.Opacity, parentStyle.VisualEffects.Opacity, static (a, v) => a with { Opacity = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.VisualEffects, visualEffects, static (s, a) => s with { VisualEffects = a });

            var displayPositioning = _computedStyle.DisplayPositioning;
            displayPositioning = displayPositioning
                .SetPropertyValueShared(cache, displayPositioning.Display, parentStyle.DisplayPositioning.Display, static (a, v) => a with { Display = v })
                .SetPropertyValueShared(cache, displayPositioning.Float, parentStyle.DisplayPositioning.Float, static (a, v) => a with { Float = v })
                .SetPropertyValueShared(cache, displayPositioning.OverflowX, parentStyle.DisplayPositioning.OverflowX, static (a, v) => a with { OverflowX = v })
                .SetPropertyValueShared(cache, displayPositioning.OverflowY, parentStyle.DisplayPositioning.OverflowY, static (a, v) => a with { OverflowY = v })
                .SetPropertyValueShared(cache, displayPositioning.Position, parentStyle.DisplayPositioning.Position, static (a, v) => a with { Position = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.DisplayPositioning, displayPositioning, static (s, a) => s with { DisplayPositioning = a });

            var boxModel = _computedStyle.BoxModel;
            boxModel = boxModel
                .SetPropertyValueShared(cache, boxModel.Height, parentStyle.BoxModel.Height, static (a, v) => a with { Height = v })
                .SetPropertyValueShared(cache, boxModel.MaxHeight, parentStyle.BoxModel.MaxHeight, static (a, v) => a with { MaxHeight = v })
                .SetPropertyValueShared(cache, boxModel.MarginBottom, parentStyle.BoxModel.MarginBottom, static (a, v) => a with { MarginBottom = v })
                .SetPropertyValueShared(cache, boxModel.MarginLeft, parentStyle.BoxModel.MarginLeft, static (a, v) => a with { MarginLeft = v })
                .SetPropertyValueShared(cache, boxModel.MarginRight, parentStyle.BoxModel.MarginRight, static (a, v) => a with { MarginRight = v })
                .SetPropertyValueShared(cache, boxModel.MarginTop, parentStyle.BoxModel.MarginTop, static (a, v) => a with { MarginTop = v })
                .SetPropertyValueShared(cache, boxModel.Left, parentStyle.BoxModel.Left, static (a, v) => a with { Left = v })
                .SetPropertyValueShared(cache, boxModel.PaddingLeft, parentStyle.BoxModel.PaddingLeft, static (a, v) => a with { PaddingLeft = v })
                .SetPropertyValueShared(cache, boxModel.PaddingBottom, parentStyle.BoxModel.PaddingBottom, static (a, v) => a with { PaddingBottom = v })
                .SetPropertyValueShared(cache, boxModel.PaddingRight, parentStyle.BoxModel.PaddingRight, static (a, v) => a with { PaddingRight = v })
                .SetPropertyValueShared(cache, boxModel.PaddingTop, parentStyle.BoxModel.PaddingTop, static (a, v) => a with { PaddingTop = v })
                .SetPropertyValueShared(cache, boxModel.Top, parentStyle.BoxModel.Top, static (a, v) => a with { Top = v })
                .SetPropertyValueShared(cache, boxModel.Width, parentStyle.BoxModel.Width, static (a, v) => a with { Width = v })
                .SetPropertyValueShared(cache, boxModel.MaxWidth, parentStyle.BoxModel.MaxWidth, static (a, v) => a with { MaxWidth = v })
                .SetPropertyValueShared(cache, boxModel.MinWidth, parentStyle.BoxModel.MinWidth, static (a, v) => a with { MinWidth = v })
                // box-sizing moved out of the "always" section (it no longer inherits, per the
                // spec-compliance fix above) - but same reasoning as BoxDecorationBreak/the break
                // properties/PdfTagType below: a structural duplicate is a fragment of the SAME
                // element, so its own resolved box-sizing must still carry over, or CssProxyBox's
                // repeated header/footer and DomParser's inline/block split would silently revert to
                // content-box regardless of what the source element actually declared.
                .SetPropertyValueShared(cache, boxModel.BoxSizing, parentStyle.BoxModel.BoxSizing, static (a, v) => a with { BoxSizing = v });
            // Bottom/Right: the pre-split CssBoxProperties had a private _bottom/_right field pair that
            // this branch copied, but Bottom/Right's real getters/setters never read or wrote those fields
            // (they were independent auto-properties) - so a structural duplicate's Bottom/Right silently
            // never inherited the source box's value, always keeping the CSS initial "auto", even though
            // CSS 2.1 §9.4.3 says a relatively/absolutely positioned box's offsets should apply here too
            // (a structural duplicate is a fragment of the same source box, same as BoxDecorationBreak/
            // PdfTagType/the break properties below). Unifying storage onto ComputedStyle.BoxModel.Bottom/.Right
            // fixes this for real - see ComputedStyleTests.InheritStyle_Everything_CopiesBottomAndRight.
            boxModel = boxModel
                .SetPropertyValueShared(cache, boxModel.Bottom, parentStyle.BoxModel.Bottom, static (a, v) => a with { Bottom = v })
                .SetPropertyValueShared(cache, boxModel.Right, parentStyle.BoxModel.Right, static (a, v) => a with { Right = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.BoxModel, boxModel, static (s, a) => s with { BoxModel = a });

            var textDecoration = _computedStyle.TextDecoration;
            textDecoration = textDecoration
                .SetPropertyValueShared(cache, textDecoration.TextDecorationLine, parentStyle.TextDecoration.TextDecorationLine, static (a, v) => a with { TextDecorationLine = v })
                .SetPropertyValueShared(cache, textDecoration.TextDecorationStyle, parentStyle.TextDecoration.TextDecorationStyle, static (a, v) => a with { TextDecorationStyle = v })
                .SetPropertyValueShared(cache, textDecoration.TextDecorationColor, parentStyle.TextDecoration.TextDecorationColor, static (a, v) => a with { TextDecorationColor = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.TextDecoration, textDecoration, static (s, a) => s with { TextDecoration = a });

            // Same reasoning as PdfTagType below: not inherited, but a structural duplicate of the same
            // element's box has to carry the element's own resolved value.
            var breakArea = _computedStyle.Break;
            breakArea = breakArea
                .SetPropertyValueShared(cache, breakArea.BoxDecorationBreak, parentStyle.Break.BoxDecorationBreak, static (a, v) => a with { BoxDecorationBreak = v })
                // The break properties are not inherited either (css-break-3 §3.1/§3.2), so they are
                // rightly absent from the "always" section above - but a structural duplicate is a
                // fragment of the same element, and §3 attaches these values to the element, not to one of
                // its boxes. Without this a split block loses its own break-inside: avoid and a repeated
                // <thead> loses its break-after: avoid, silently, since the initial value is the
                // permissive "auto".
                .SetPropertyValueShared(cache, breakArea.BreakBefore, parentStyle.Break.BreakBefore, static (a, v) => a with { BreakBefore = v })
                .SetPropertyValueShared(cache, breakArea.BreakAfter, parentStyle.Break.BreakAfter, static (a, v) => a with { BreakAfter = v })
                .SetPropertyValueShared(cache, breakArea.BreakInside, parentStyle.Break.BreakInside, static (a, v) => a with { BreakInside = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, _computedStyle.Break, breakArea, static (s, a) => s with { Break = a });

            // Not a real inherited property (never copied in the "always" section above, so
            // ordinary parent->child cascade seeding never touches it) - but every "everything"
            // call site here (CssProxyBox's repeated-header/footer clone, DomParser's inline/block
            // box-splitting) represents a structural duplicate of the SAME source box's own
            // resolved content, not real ancestor->descendant inheritance, so its own resolved
            // tag type must carry over too.
            //
            // bookmark-level/-label/-state/-target deliberately do NOT get the same treatment: a
            // bookmark is per-SOURCE-ELEMENT (one outline entry per element), not per-box like a
            // structure-tree tag. DomParser's inline/block box-splitting produces multiple sibling
            // CssBoxes for the SAME element (e.g. bookmark-level on a <span> that wraps a block child) -
            // carrying bookmark metadata into "everything" would give every split fragment its own
            // bookmark, each with only its own fragment's content(text), instead of the one bookmark the
            // whole element should produce. CssProxyBox's repeated header/footer clone (the other
            // "everything" caller) never reaches DomUtils.GetAllLinkAndBookmarkBoxes's walk at all (its
            // subtree isn't reachable via CssBox.Boxes), so there is no case where carrying these over
            // would help - only ones where it would duplicate.
            // -peachpdf-pdf-form-field and its three sub-setting longhands get the same treatment as
            // PdfTagType above, for the same reason: a structural duplicate (a form field cloned into
            // a repeated table header/footer via CssProxyBox) is a fragment of the SAME source
            // element, so its own resolved classification must carry over rather than reverting to
            // "auto"/"none".
            var generatedContent = _computedStyle.GeneratedContent;
            var newGeneratedContent = generatedContent
                .SetPropertyValueShared(cache, generatedContent.PdfTagType, parentStyle.GeneratedContent.PdfTagType, static (a, v) => a with { PdfTagType = v })
                .SetPropertyValueShared(cache, generatedContent.PdfFormField, parentStyle.GeneratedContent.PdfFormField, static (a, v) => a with { PdfFormField = v })
                .SetPropertyValueShared(cache, generatedContent.PdfFormFieldAutoFontSize, parentStyle.GeneratedContent.PdfFormFieldAutoFontSize, static (a, v) => a with { PdfFormFieldAutoFontSize = v })
                .SetPropertyValueShared(cache, generatedContent.PdfFormFieldComb, parentStyle.GeneratedContent.PdfFormFieldComb, static (a, v) => a with { PdfFormFieldComb = v })
                .SetPropertyValueShared(cache, generatedContent.PdfFormFieldDoNotScroll, parentStyle.GeneratedContent.PdfFormFieldDoNotScroll, static (a, v) => a with { PdfFormFieldDoNotScroll = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationType, parentStyle.GeneratedContent.PdfAnnotationType, static (a, v) => a with { PdfAnnotationType = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationAttachment, parentStyle.GeneratedContent.PdfAnnotationAttachment, static (a, v) => a with { PdfAnnotationAttachment = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationTitle, parentStyle.GeneratedContent.PdfAnnotationTitle, static (a, v) => a with { PdfAnnotationTitle = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationContents, parentStyle.GeneratedContent.PdfAnnotationContents, static (a, v) => a with { PdfAnnotationContents = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationAuthor, parentStyle.GeneratedContent.PdfAnnotationAuthor, static (a, v) => a with { PdfAnnotationAuthor = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationIcon, parentStyle.GeneratedContent.PdfAnnotationIcon, static (a, v) => a with { PdfAnnotationIcon = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationColor, parentStyle.GeneratedContent.PdfAnnotationColor, static (a, v) => a with { PdfAnnotationColor = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationPosition, parentStyle.GeneratedContent.PdfAnnotationPosition, static (a, v) => a with { PdfAnnotationPosition = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationCreateDate, parentStyle.GeneratedContent.PdfAnnotationCreateDate, static (a, v) => a with { PdfAnnotationCreateDate = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationModifyDate, parentStyle.GeneratedContent.PdfAnnotationModifyDate, static (a, v) => a with { PdfAnnotationModifyDate = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationMerge, parentStyle.GeneratedContent.PdfAnnotationMerge, static (a, v) => a with { PdfAnnotationMerge = v })
                .SetPropertyValueShared(cache, generatedContent.PdfAnnotationPath, parentStyle.GeneratedContent.PdfAnnotationPath, static (a, v) => a with { PdfAnnotationPath = v });
            _computedStyle = _computedStyle.AdoptAreaShared(cache, generatedContent, newGeneratedContent, static (s, a) => s with { GeneratedContent = a });
        }

        /// <summary>
        /// <c>word-spacing</c>'s and <c>letter-spacing</c>'s hook (the <c>html.valueComputation</c> "no-ems" case), run against the raw
        /// authored text. It leaves an <c>em</c> length as it is: it cannot be made absolute yet, because declarations apply in source order and
        /// this box's own <c>font-size</c>, which <c>em</c> is measured against (CSS Values 4 §6.1.1), may be declared after it, or by a rule
        /// applied later. Converting here used the parent's font size then (issue #2560). <see cref="ResolveDeclaredEmLengths"/> does it once the
        /// cascade has settled, as <see cref="ResolveDeclaredLineHeight"/> does for <c>line-height</c>.
        /// </summary>
        /// <remarks>
        /// Internal, not protected: for a <c>keyword-or-value</c>-shaped property, <c>RegistryEmitter.BuildHtmlAssignment</c> calls this from the
        /// generated <c>CssPropertyRegistry</c> class (a same-assembly, but unrelated, type) - see the source generator's
        /// <c>StylePropertiesEmitter</c> doc comment.
        /// </remarks>
        internal string NoEms(string length) => length;

        /// <summary>Like <see cref="NoEms"/>, for <c>text-indent</c>'s compound <c>&lt;length-percentage&gt; &amp;&amp; hanging? &amp;&amp; each-line?</c> grammar.</summary>
        internal string NoEmsTextIndent(string value) => value;

        /// <summary>
        /// Makes an <c>em</c> length in this box's <c>word-spacing</c>, <c>letter-spacing</c> or <c>text-indent</c> absolute, now that its
        /// <c>font-size</c> is final. These are inherited, and a descendant inherits the computed length (CSS Values 4 §6.1.1): left as
        /// <c>1em</c>, each would measure it against its own font size. An <c>em</c> can only have been declared here: a value inherited from
        /// the parent was made absolute there, so no flag has to travel with the style (the cascade hands a box the style it computed
        /// before this ran, see <c>ElementCascade</c>).
        /// </summary>
        internal void ResolveDeclaredEmLengths()
        {
            if (IsEm(WordSpacing) && ConvertedEms(WordSpacing.ToString()) is { } wordSpacing)
                WordSpacing = CssKeywordOrValueParser.FromCssText<NormalKeyword, LengthOrCalc>(
                    wordSpacing, Map.NormalKeywords, CssValueParser.TryParseLengthOrCalc, NormalKeyword.Normal);

            if (IsEm(LetterSpacing) && ConvertedEms(LetterSpacing.ToString()) is { } letterSpacing)
                LetterSpacing = CssKeywordOrValueParser.FromCssText<NormalKeyword, LengthOrCalc>(
                    letterSpacing, Map.NormalKeywords, CssValueParser.TryParseLengthOrCalc, NormalKeyword.Normal);

            if (TextIndent is { } indentText && indentText.Contains("em", StringComparison.OrdinalIgnoreCase)
                && TryParseTextIndent(indentText, out var indent, out var hasHanging, out var hasEachLine) && ConvertedEms(indent) is { } converted)
            {
                List<string> parts = [converted];
                if (hasHanging) parts.Add(Keywords.Hanging);
                if (hasEachLine) parts.Add(Keywords.EachLine);
                TextIndent = string.Join(' ', parts);
            }

            static bool IsEm(CssProperty<CssKeywordOrValue<NormalKeyword, LengthOrCalc>> property) =>
                property.Value.Value is { IsCalc: false, Length.Type: Length.Unit.Em };
        }

        /// <summary>An <c>em</c> length in points against this box's font size, or null for anything else.</summary>
        private string? ConvertedEms(string? length)
        {
            if (string.IsNullOrEmpty(length)) return null;

            // GetEmHeight() is in true CSS points. The result is later re-parsed through ParseLength - so serialize as "pt" (identity), not
            // "px" (which resolves at the spec-correct 0.75pt and would shrink the value on re-parse).
            var len = new CssLength(length);
            return len.Unit == CssUnit.Ems ? len.ConvertEmToPoints(GetEmHeight()).ToString() : null;
        }

        /// <summary><c>text-indent</c>'s length and keywords, or false for a global keyword or an invalid value.</summary>
        private static bool TryParseTextIndent(string? value, out string length, out bool hasHanging, out bool hasEachLine)
        {
            length = string.Empty;
            hasHanging = hasEachLine = false;
            if (string.IsNullOrEmpty(value)) return false;

            using var pooledTokens = CssValueParser.GetCssTokensPooled(value);
            List<Token> tokens = pooledTokens;
            if (!TextIndentGrammar.TryParse(tokens, out var parsed, out hasHanging, out hasEachLine)) return false;

            length = parsed.Text;
            return true;
        }

        /// <summary>
        /// <c>font-size</c>'s eager em/ex/ch/percent/smaller/larger-to-absolute-points resolution, run by
        /// <c>RegistryEmitter.BuildHtmlAssignment</c> (the generated <c>CssPropertyRegistry</c>, a
        /// same-assembly but unrelated class - see <see cref="NoEms"/>'s own doc comment for why) against
        /// the raw authored text before <c>CssKeywordOrValueParser.FromCssText</c> parses it into
        /// <see cref="FontSize"/>'s typed union. <c>calc()</c>, <c>rem</c>, and viewport units
        /// (<c>vw</c>/etc.) stay lazy, resolved later by <see cref="DerivedStyle.ActualFont"/> via
        /// <see cref="FontSizeResolver"/>: <c>calc()</c> needs real layout-time container-query information
        /// not available at cascade time (the same reason every other <c>calc()</c>-accepting
        /// keyword-or-value property defers through <see cref="PeachBrackets.Css.LengthOrCalc"/>), <c>rem</c>
        /// resolves against a single, non-chained reference so it can't compound across generations
        /// regardless of when it resolves, and a viewport unit isn't parent-relative at all (it resolves
        /// against the page box, not the parent's font), so it has no compounding-across-generations risk
        /// to eagerly guard against either. Every other parent-relative form needs eager conversion here
        /// because <c>InheritStyle</c> adopts the whole <c>Font</c> area from parent to child *by
        /// reference* - a value left as raw relative text would be re-resolved by every non-overriding
        /// descendant against its own immediate parent, compounding the multiplier once per generation
        /// (the bug fixed by making this eager - see PR #632's own notes for the original investigation).
        /// <c>ch</c>/<c>cap</c>/<c>ic</c>/<c>lh</c> are measured from the PARENT's font just like <c>ex</c> (see
        /// <see cref="Length.ToPixels"/>) and so need the exact same eager treatment for the exact same reason;
        /// the root-element variants (<c>rex</c>/<c>rch</c>/...) are single-reference like <c>rem</c> and stay lazy.
        /// </summary>
        internal string ResolveFontSizeValueComputation(string value)
        {
            FontSizeDeclared = true;
            var screen = IsScreenMedia;
            var trimmed = value.Trim();
            if (CssValueParser.IsCalcFunction(value))
            {
                // Computed value is an absolute length that descendants inherit (CSS Fonts 4 §2.5); left as
                // text, every inheriting descendant would apply the calc() again against its own parent.
                var calcParent = ParentCarrier;
                var parentSizePt = calcParent is null
                    ? DefaultFontResolver.Medium(screen)
                    : calcParent.GetEmHeight();

                if (IsParentRelativeOnlyCalc(value))
                {
                    var points = FontSizeResolver.Resolve(trimmed, parentSizePt, parentSizePt, fonts: calcParent?.DerivedStyle, screen: screen);
                    return $"{points.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)}pt";
                }

                // rem, a root-element unit, a viewport unit or a container unit still needs a layout-time basis, so the
                // calc() stays lazy - but its parent-relative terms are known now and are made absolute, so a descendant
                // that inherits the text has nothing left to measure against its own parent.
                return ParentRelativeTerm().Replace(trimmed, match =>
                {
                    var points = FontSizeResolver.Resolve(match.Value, parentSizePt, parentSizePt, fonts: calcParent?.DerivedStyle, screen: screen);
                    return $"{points.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)}pt";
                });
            }

            if (!CssValueParser.IsCalcFunction(value) && ParentCarrier is { } parent)
            {
                bool matches;
                using (var pooledTokens = CssValueParser.GetCssTokensPooled(value))
                {
                    List<Token> tokens = pooledTokens;
                    matches = (tokens is [{ Type: TokenType.Dimension or TokenType.Percentage } unitToken] &&
                        Length.GetUnit(unitToken.Unit) is Length.Unit.Em or Length.Unit.Ex or Length.Unit.Ch or Length.Unit.Cap or Length.Unit.Ic or Length.Unit.Lh or Length.Unit.Percent
                     || trimmed.Equals(Keywords.Smaller, StringComparison.OrdinalIgnoreCase)
                     || trimmed.Equals(Keywords.Larger, StringComparison.OrdinalIgnoreCase));
                }

                if (matches)
                {
                    var parentSizePt = parent.GetEmHeight();

                    var points = FontSizeResolver.Resolve(trimmed, parentSizePt, parentSizePt, fonts: parent.DerivedStyle, screen: screen);
                    return $"{points.ToString(System.Globalization.NumberFormatInfo.InvariantInfo)}pt";
                }
            }

            return value;
        }

        /// <summary>A number with a parent-relative unit (or a percentage) inside a <c>font-size</c> <c>calc()</c>.</summary>
        [System.Text.RegularExpressions.GeneratedRegex(@"(?<![\w.])[-+]?(?:\d+\.?\d*|\.\d+)(?:em|ex|ch|cap|ic|lh|%)(?![\w%])", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
        private static partial System.Text.RegularExpressions.Regex ParentRelativeTerm();

        /// <summary>
        /// Whether a <c>font-size</c> <c>calc()</c> uses only absolute units and the parent-relative ones
        /// (<c>em</c>/<c>ex</c>/<c>ch</c>/<c>cap</c>/<c>ic</c>/<c>lh</c>/<c>%</c>), so it can be computed at cascade
        /// time. One using <c>rem</c>, a root-element unit, a viewport unit or a container unit needs
        /// layout-time information and stays lazy.
        /// </summary>
        private static bool IsParentRelativeOnlyCalc(string value)
        {
            using var pooledTokens = CssValueParser.GetCssTokensPooled(value);
            List<Token> tokens = pooledTokens;
            return OnlyParentRelativeUnits(tokens);
        }

        private static bool OnlyParentRelativeUnits(IReadOnlyList<Token> tokens)
        {
            foreach (var token in tokens)
            {
                if (token.Type == TokenType.Function)
                {
                    // calc()/min()/max()/clamp() nest their operands inside the function token.
                    if (!OnlyParentRelativeUnits(token.ArgumentTokens)) return false;
                    continue;
                }

                if (token.Type != TokenType.Dimension) continue;

                var allowed = Length.GetUnit(token.Unit) is Length.Unit.None or Length.Unit.Px or Length.Unit.Cm
                    or Length.Unit.Mm or Length.Unit.In or Length.Unit.Pt or Length.Unit.Pc or Length.Unit.Q
                    or Length.Unit.Em or Length.Unit.Ex or Length.Unit.Ch or Length.Unit.Cap or Length.Unit.Ic
                    or Length.Unit.Lh;
                if (!allowed) return false;
            }

            return true;
        }

        /// <summary>Whether a <c>font-size</c> declaration (a rule, a <c>style</c> attribute or a presentational hint) was applied to this very box, as opposed to the size being inherited.</summary>
        internal bool FontSizeDeclared { get; set; }

        /// <summary>
        /// Whether the document is laid out for a screen, which is what gives it the browsers' default type size (16 px) and keyword scale
        /// rather than the paper default.
        /// </summary>
        internal bool IsScreenMedia => HtmlContainer?.Continuous == true;

        /// <summary>The document's <c>@font-palette-values</c> registry, or null when none/unavailable.</summary>
        internal IReadOnlyDictionary<(string Name, string Family), RegisteredFontPalette>? FontPaletteValuesRegistry
            => HtmlContainer?.FontPaletteValues;

        /// <summary>The document's <c>@font-feature-values</c> registry, or null when none/unavailable.</summary>
        internal IReadOnlyDictionary<(string Family, FontFeatureValueBlockKind Kind, string Name), RegisteredFontFeatureValues>? FontFeatureValuesRegistry
            => HtmlContainer?.FontFeatureValues;

        /// <summary>
        /// The page box's own size, resolved for <c>vw</c>/<c>vh</c>/<c>vi</c>/<c>vb</c>/<c>vmin</c>/
        /// <c>vmax</c> unit resolution (CSS Values and Units 4 §6.2) and as the small-viewport fallback
        /// for a <c>cq*</c> unit with no eligible ancestor container (<see cref="GetContainerRelativeUnitBasis"/>).
        /// There is no scrollbar or dynamic browser chrome in a paged medium, so this is also the basis
        /// for the <c>sv*</c>/<c>lv*</c>/<c>dv*</c> variants - they are numerically identical here.
        /// <c>ViewportWidthPt</c>/<c>ViewportHeightPt</c> are always the page's own physical width/height
        /// (for <c>vw</c>/<c>vh</c>); <c>ViewportInlineSizePt</c>/<c>ViewportBlockSizePt</c> are the
        /// page's size along the root element's own inline/block axis (for <c>vi</c>/<c>vb</c>), which
        /// rotates onto the orthogonal physical axis under a <c>vertical-rl</c>/<c>vertical-lr</c> root
        /// (CSS Writing Modes 4 §7.1) - the two pairs only diverge for a vertical root.
        /// <para>
        /// Deliberately the document's single base/configured size, not a per-page one, even for a mixed
        /// page-size document where a named page's own physical size differs from the base: CSS Values
        /// and Units 4 §6.2 defines viewport units against one viewport for the whole rendering, with no
        /// per-fragmentainer concept analogous to css-break-3 §5.1's percentage-resolution carve-out
        /// (that section is scoped to a percentage resolving against a containing block, which viewport
        /// units by definition don't do) - the same "pinned to a single reference, not per-page" role the
        /// true initial containing block plays (<see cref="CssLayoutEngine.GetBoxHeight"/>'s
        /// <c>box == box.ContainingBlock</c> branch, css-page-3 §3).
        /// </para>
        /// </summary>
        internal (double? ViewportWidthPt, double? ViewportHeightPt, double? ViewportInlineSizePt, double? ViewportBlockSizePt) GetViewportUnitBasis()
        {
            var container = HtmlContainer;
            if (container is null) return (null, null, null, null);

            var size = container.PageSize;
            // Same double.MaxValue sentinel guard HasRealPageGrid/UseVariableInlineMeasure already use for an
            // unpaginated/measurement pass with no real page geometry yet.
            double? width = size.Width is > 0 and < double.MaxValue - 1 ? size.Width : null;
            double? height = container.Continuous
                ? container.ViewportHeight
                : size.Height is > 0 and < double.MaxValue - 1 ? size.Height : null;

            var rootIsVertical = container.RootWritingMode.IsVertical();
            double? inlineSizePt = rootIsVertical ? height : width;
            double? blockSizePt = rootIsVertical ? width : height;

            return (width, height, inlineSizePt, blockSizePt);
        }

        /// <summary>
        /// Resolves a font for a size in true CSS points. The render context takes a size in layout units (points times
        /// <c>LayoutUnitsPerPoint</c>) and builds the font at <c>size / LayoutUnitsPerPoint</c> points, so the point size is scaled up
        /// here; the font's <c>Size</c> then comes back in points whatever the layout scale.
        /// </summary>
        internal Font? GetCachedFont(string fontFamily, double fsize, PaintFontStyle st, double? weight = null, double? stretch = null, double? obliqueSkewSinus = null, string? variations = null)
        {
            return FontFamilyResolver.Resolve(HtmlContainer!.RenderContext, fontFamily, fsize * HtmlContainer.RenderContext.LayoutUnitsPerPoint, st, weight, stretch, obliqueSkewSinus, variations);
        }

        internal Font? GetCachedFontForCodepoint(string fontFamily, double fsize, PaintFontStyle st, System.Text.Rune codepoint, double? weight = null, double? stretch = null, double? obliqueSkewSinus = null, EmojiPresentation presentation = EmojiPresentation.NoPreference, string? variations = null)
        {
            return FontFamilyResolver.Resolve(HtmlContainer!.RenderContext, fontFamily, fsize * HtmlContainer.RenderContext.LayoutUnitsPerPoint, st, codepoint, weight, stretch, obliqueSkewSinus, presentation, variations);
        }

        internal PaintColor GetActualColor(string colorStr)
        {
            using var colorScheme = ColorSchemeScope.Enter(UsesDarkColorScheme);
            return HtmlContainer!.CssParser.ParseColor(colorStr);
        }

        /// <summary>As <see cref="UsesDarkColorScheme"/>, read from the style as it is now, for a cascade still in progress.</summary>
        internal bool UsesDarkColorSchemeNow => DerivedStyle.ComputeUsesDarkColorScheme();

        /// <summary>
        /// <c>line-height</c>'s hook, run by <c>RegistryEmitter.BuildHtmlAssignment</c> against the raw authored text
        /// (the <c>html.valueComputation</c> "line-height" case). It only notes the declaration: the value cannot be made
        /// absolute yet, because declarations apply in source order and this box's own <c>font-size</c> (what <c>em</c>/
        /// <c>%</c> are measured against) may be declared after it. <see cref="ResolveDeclaredLineHeight"/> does it
        /// once the cascade has settled.
        /// </summary>
        internal string ResolveLineHeightValueComputation(string value)
        {
            LineHeightDeclared = true;
            return value;
        }

        /// <summary>Whether a declaration set <c>math-depth</c> on this box (not inherited): an author's value outranks the <c>scriptlevel</c> attribute, even when it is the depth the box would have had.</summary>
        internal bool MathDepthDeclared { get; set; }

        /// <summary>Whether the used <c>color-scheme</c> is dark: the scheme of <c>light-dark()</c> and the system colours read for this box.</summary>
        internal bool UsesDarkColorScheme => DerivedStyle.UsesDarkColorScheme;

        internal abstract ICssDomNode SelectorNode { get; }

        /// <summary>The source tag of the element this style is of, or null for a style that is no element's.</summary>
        internal abstract HtmlTag? ElementTag { get; }

        /// <summary>Whether the element is inside content of the SVG or MathML namespace (and not at an integration point back to HTML).</summary>
        internal abstract bool InForeignContent { get; }

        /// <summary>Whether this is a MathML formula's own box (the root a formula's layout is made for).</summary>
        internal virtual bool IsFormulaBox => false;

        /// <summary>
        /// Whether a declaration of this element used <c>sibling-index()</c> or <c>sibling-count()</c>. Its style
        /// then depends on its place among its siblings, so a sibling with the same tag and attributes must not
        /// adopt it (see <c>DomParser</c>'s sibling style sharing).
        /// </summary>
        internal bool UsesSiblingPosition { get; set; }

        /// <summary>Whether this carrier is the style of an element (a box with no element, an anonymous or text box, has none).</summary>
        internal abstract bool HasElement { get; }




        /// <summary>The language of the element, from its <c>lang</c> or what it inherits.</summary>
        internal abstract string? Language { get; }

        /// <summary>Whether this is a part of an inline box a block split in two.</summary>
        internal abstract bool IsInlineBoxSplitByBlock { get; set; }

        /// <summary>The sizes the container-relative units (<c>cqw</c> and the rest) are taken against, where there is a size container.</summary>
        internal abstract (double? WidthPt, double? HeightPt, double? InlineSizePt, double? BlockSizePt) GetContainerRelativeUnitBasis();





        /// <summary>Gets the size of 1em, per spec: the element's own computed font-size.</summary>
        public double GetEmHeight() => DerivedStyle.GetEmHeight();

        /// <summary>Gets the height of the root font.</summary>
        public double GetRemHeight() => DerivedStyle.GetRemHeight();

        /// <summary>Whether padding applies to the element: not to table row groups, rows and columns (CSS 2.1 section 8.4); a cell does take padding.</summary>
        internal bool PaddingApplies => DerivedStyle.ActualDisplay is not (Keywords.TableRowGroup or Keywords.TableHeaderGroup or Keywords.TableFooterGroup
            or Keywords.TableRow or Keywords.TableColumnGroup or Keywords.TableColumn);

        /// <summary>The container's cache that equal areas are interned in, or null when the carrier is in none.</summary>
        internal virtual StyleTransitionCache? Transitions => null;

        /// <summary>The values derived from the style that a write to a property makes stale, or null when the carrier derives none.</summary>
        internal virtual DerivedStyle? Derived => null;
    }
}
