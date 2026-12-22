using PeachDrawing.Text.Shaping;
using PeachDrawing.Text.Unicode;
using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;

namespace PeachBrackets.Html.Paint
{
    /// <summary>
    /// The text half of the painter: drawing a fragment's laid-out words.
    /// </summary>
    internal sealed partial class FragmentPainter
    {
        /// <summary>
        /// Paints all the words of one fragment, each at its own fragment rectangle. <c>text-overflow</c>
        /// (like <c>overflow</c> itself - CSS Overflow 3 applies both to "block containers") is read off
        /// <paramref name="box"/>'s own <see cref="CssBox.ContainingBlock"/>, not <paramref name="box"/>
        /// directly: the box actually holding words is routinely a plain inline run - an anonymous
        /// wrapper CssBox.ParseToWords produces for a block element's own direct text, or a real
        /// <c>&lt;span&gt;</c> - never the block container the style was declared on, exactly mirroring
        /// how <c>RenderUtils.OverflowClipOf</c>/<c>TryPushOverflowClip</c> already resolve an ancestor's
        /// <c>overflow: hidden</c> for this same box.
        /// </summary>
        /// <remarks>
        /// Gated on <c>Overflow.Hidden</c> specifically, not "anything but visible": <c>auto</c>/
        /// <c>scroll</c> don't establish a real clip in this renderer either
        /// (<c>RenderUtils.OverflowClipOf</c> only special-cases <c>Hidden</c> - there is no interactive
        /// scrolling in a PDF, so this renderer already lets <c>auto</c>/<c>scroll</c> content overflow
        /// unclipped, see the <c>overflow</c> property's own <c>css-properties.json</c> comment), so an
        /// ellipsis over still-unclipped content would be a confusing half-effect. This also means
        /// <see cref="Fragments.BoxFragment.OverflowClip"/> - resolved by that exact same walk, over that
        /// exact same starting box and exact same <c>Hidden</c> check - is populated whenever ellipsis is
        /// active on a page-walked box, so <see cref="PaintWordsWithEllipsis"/> uses it as the containing
        /// block's own content-edge rectangle instead of needing that box's own fragment. It is not populated
        /// for the words of a <c>float: footnote</c> body (painted on its own, outside the page walk): there the
        /// text paints untruncated.
        /// </remarks>
        /// <param name="g">the device to draw into</param>
        /// <param name="box">the box whose text style is painted</param>
        /// <param name="fragment">the fragment whose words are painted</param>
        private void PaintWords(Canvas g, CssBox box, BoxFragment fragment)
        {
            if (box.Width is null or { Length: <= 0 }) return;

            var containingBlock = box.ContainingBlock;

            if (!EllipsisActive(containingBlock) || fragment.Lines.Count == 0)
            {
                PaintWordSequence(g, box, fragment.Words);
                return;
            }

            PaintWordsWithEllipsis(g, box, containingBlock, fragment);
        }

        /// <summary>
        /// Paints an ordered sequence of words - the ordinary (no truncation) path, and also what a
        /// truncated line's own surviving whole words are painted through. Identical to what
        /// <see cref="PaintWords"/> always did before <c>text-overflow</c> existed, just made reusable
        /// over an arbitrary (not necessarily <see cref="Fragments.BoxFragment.Words"/> itself) ordered
        /// list.
        /// </summary>
        private void PaintWordSequence(Canvas g, CssBox box, IReadOnlyList<TextFragment> words)
        {
            foreach (var wordFragment in words)
            {
                var word = wordFragment.Word;
                if (word.IsLineBreak) continue;
                if (word.IsImage)
                {
                    // Painted by its content painter, but still the word a separator after it follows.
                    RememberPaintedWord(g, word, wordFragment.Rect);
                    continue;
                }
                var clip = ClipForCulling(g);
                clip.Intersect(wordFragment.Rect);

                // A word whose box was relocated to the next page's content top (keep-with-next,
                // break-inside:avoid, orphans/widows) sits exactly flush against the previous page's
                // clip bottom - Rect.Intersect can land a hair off exact zero in either direction
                // (floating-point rounding across the several arithmetic steps a relocated box's Y goes
                // through), so neither Rect.Empty nor a strict zero check reliably catches it; the
                // epsilon does. Without this, a fully-clipped (invisible on screen, but present in the
                // content stream and text-extraction layer) duplicate of the word painted on the page it
                // just left. See GitHub issue #113.
                // A word a negative word-spacing pulled to zero width is still drawn (its letters overlap), so only its height says whether it is on the page:
                // a word wholly outside the clip has an empty intersection, zero high.
                var invisible = (clip.Width <= VisibilityClipEpsilon && !IsCollapsedByNegativeWordSpacing(word, box))
                    || clip.Height <= VisibilityClipEpsilon;
#if DEBUG
                TraceWord(wordFragment, clip, drawn: !invisible);
#endif
                if (invisible)
                {
                    if (!_textOnly) RecordIfPastPageEnd(wordFragment);
                    continue;
                }

                // Past this point the word IS drawn, and the surviving intersection can still be
                // smaller than the word itself - the glyphs go into the content stream whole and the
                // PDF clip operator truncates them on the page. That is invisible to any validator
                // that reads the content stream back, so record it here, where the intersection has
                // already been computed. Detection only: nothing about what is painted changes.
                RecordIfClipped(word, wordFragment.Rect, clip);

                if (word is CssRectLeader leader)
                {
                    PaintLeader(g, leader.FirstLineStyle ?? box, leader, wordFragment.Rect);
                    RememberPaintedWord(g, word, wordFragment.Rect);
                    continue;
                }

                var text = word.FirstLineText ?? word.Text!;
                // A ::first-line override (FirstLineText) is its own independently-mirrored string
                // derived from OriginalText, not from PreMirrorText - only the ordinary (non-overridden)
                // path has a known logical-order source to recover for ToUnicode text extraction. text
                // itself equals PreMirrorText whenever this word was never actually mirrored (the
                // overwhelming common case) - CharacterMapInfo.AddShapedText's own remap formula needs a
                // *positionally-aligned* logical source (see its own remarks), so only a genuinely
                // mirrored word's PreMirrorText gets reversed (ReverseRunes - position only, no
                // re-mirroring) before being handed down; passing it unconditionally would misalign an
                // unmirrored word's own already-correct (identity) logical text.
                string? logicalText = null;
                if (word.FirstLineText is null && word is CssRectWord { } rectWord && rectWord.PreMirrorText != text)
                    logicalText = Bidi.Reverse(rectWord.PreMirrorText);
                var separatorEdge = PrecedingWordEdge(g, word, wordFragment.Rect);
                if ((container.SelectionModel is not null || container.HighlightLayers.Count > 0)
                    && !box.WritingMode.Value.IsVertical()
                    && HighlightLayersOf(word) is { } highlightLayers)
                {
                    PaintHighlightedWord(g, box, word, wordFragment.Rect, text, logicalText, separatorEdge, highlightLayers);
                }
                else
                {
                    DrawWordGlyphs(g, box, word, wordFragment.Rect, text, new Size(word.Width, word.Height), snapsThroughTranslation: SnapsThroughTranslation, logicalText: logicalText,
                        precededBySeparator: word.PrecededByWordSeparator, separatorEdge: separatorEdge);
                }
                RememberPaintedWord(g, word, wordFragment.Rect);
            }
        }

        /// <summary>The last word <see cref="PaintWordSequence"/> drew on this page, in the space it was drawn in.</summary>
        /// <param name="Word">the word</param>
        /// <param name="Index">its position in its line's logical-order <see cref="CssLineBox.Words"/></param>
        /// <param name="Rect">its fragment rectangle</param>
        /// <param name="Transform">the canvas transform it was drawn under</param>
        /// <param name="Clip">the clip it was drawn under</param>
        private readonly record struct PaintedWord(CssRect Word, int Index, Rect Rect, Matrix3x2 Transform, Rect Clip);

        /// <summary>See <see cref="PaintedWord"/>; per page, like every other piece of paint state here.</summary>
        private PaintedWord? _lastPaintedWord;

        /// <summary>Records <paramref name="word"/> as the last one drawn, for <see cref="PrecedingWordEdge"/>.</summary>
        private void RememberPaintedWord(Canvas g, CssRect word, Rect rect)
        {
            // A word on no line is remembered too, with no index, so it stops being followed by its
            // predecessor's successor.
            var index = PaintedPredecessor(word) is { } last ? last.Index + 1 : word.Line?.Words.IndexOf(word) ?? -1;
            _lastPaintedWord = new PaintedWord(word, index, rect, g.CurrentTransform, g.GetClip());
        }

        /// <summary>The last word drawn, when it is <paramref name="word"/>'s logical predecessor on its line; otherwise null.</summary>
        private PaintedWord? PaintedPredecessor(CssRect word) =>
            _lastPaintedWord is { } last
            && word.Line is { } line
            && ReferenceEquals(last.Word.Line, line)
            && last.Index + 1 < line.Words.Count
            && ReferenceEquals(line.Words[last.Index + 1], word)
                ? last
                : null;

        /// <summary>
        /// The edge of <paramref name="word"/>'s logical predecessor that faces the gap between them - its
        /// right edge for a left-to-right word, its left edge for a right-to-left one - or null when that
        /// word was not the last one drawn, was drawn under another transform or clip, or does not sit on
        /// the side of the gap it should (a direction change across it). See
        /// <see cref="PaintWordSeparator"/> for why the separator is anchored there. Under another clip -
        /// the first word inside an <c>overflow: hidden</c> inline-block, whose separator sits in the
        /// outer line's gap - the glyph would be clipped away where it is anchored.
        /// </summary>
        private SeparatorAnchor? PrecedingWordEdge(Canvas g, CssRect word, Rect rect)
        {
            if (!word.PrecededByWordSeparator || PaintedPredecessor(word) is not { } last) return null;
            if (last.Transform != g.CurrentTransform || last.Clip != g.GetClip()) return null;

            const double tolerance = 0.01;
            var wordRightToLeft = (word.BidiLevel & 1) == 1;
            if (wordRightToLeft == ((last.Word.BidiLevel & 1) == 1))
            {
                return wordRightToLeft
                    ? last.Rect.Left >= rect.Right - tolerance ? new SeparatorAnchor(last.Rect.Left, true) : null
                    : last.Rect.Right <= rect.X + tolerance ? new SeparatorAnchor(last.Rect.Right, false) : null;
            }

            // The direction changes across the gap, so the two words are generally not neighbours on the
            // page: the separator belongs to neither of them (UAX #9 N1/N2 give it the level of the
            // paragraph's own direction), and the layout reserved its advance beside its predecessor, on the side
            // the line runs toward. Anchored against the word instead, it would land at the far end of the
            // run that word starts - the space between a number and the Arabic that follows it drawn after
            // the Arabic, so the extracted text read "42مقر".
            // When the word sits right against its predecessor, the gap is on the side the word is on: a number after
            // right-to-left text takes the text's direction (N1), whatever the paragraph's, and is drawn at its left.
            if (rect.Right <= last.Rect.Left + tolerance && rect.Right >= last.Rect.Left - last.Word.Height)
                return new SeparatorAnchor(last.Rect.Left, true);
            if (rect.X >= last.Rect.Right - tolerance && rect.X <= last.Rect.Right + last.Word.Height && (last.Word.BidiLevel & 1) == 0)
                return new SeparatorAnchor(last.Rect.Right, false);

            var lineRightToLeft = word.OwnerBox.ContainingBlock.Direction.Value == DirectionMode.Rtl;
            return lineRightToLeft
                ? new SeparatorAnchor(last.Rect.Left, true)
                : new SeparatorAnchor(last.Rect.Right, false);
        }

        /// <summary>
        /// Where a word separator is anchored: the <paramref name="Edge"/> of the word before it that faces the gap,
        /// and the direction the separator itself runs in (which side of that edge its glyph is on).
        /// </summary>
        private readonly record struct SeparatorAnchor(double Edge, bool RightToLeft);

        /// <summary>
        /// Records every word of a fragment that is not painted because it lies outside the clip, and of the fragments below it, that is lost past the
        /// end of the page's content area: see <see cref="RecordIfPastPageEnd"/>.
        /// </summary>
        private void RecordWordsPastPageEnd(BoxFragment fragment)
        {
            foreach (var word in fragment.Words)
                RecordIfPastPageEnd(word);

            foreach (var child in fragment.Children)
                RecordWordsPastPageEnd(child);
        }

        /// <summary>
        /// Records a word that is not drawn because it lies wholly beyond the end of the page's content area along the line - past the right edge of
        /// the page for left-to-right text - on a line the page does reach. That is content the page was too narrow for, and nothing of it is in the
        /// output, so unlike a word the clip merely cuts it would otherwise leave no trace. A word cut off by an <c>overflow</c> clip of the
        /// document's own is the author's doing and not reported, a word above or below the page is a page break's doing, and a word before the start
        /// of the page is the usual way to hide text off-screen, so none of those is reported.
        /// </summary>
        private void RecordIfPastPageEnd(TextFragment wordFragment)
        {
            var word = wordFragment.Word;
            if (word.IsLineBreak || word.IsImage || word.IsSpaces) return;

            var rect = wordFragment.Rect;
            if (rect.Width <= VisibilityClipEpsilon || rect.Height <= VisibilityClipEpsilon) return;

            // Only the horizontal flow of text: a vertical writing mode runs its lines down the page, where an overflow is a different story.
            if (word.OwnerBox.WritingMode.Value.IsVertical()) return;

            var page = container.PageClipOverride ?? container.PageBoxRect;
            var rightToLeft = word.OwnerBox.ContainingBlock.Direction.Value == DirectionMode.Rtl;
            var pastEnd = rightToLeft ? rect.Right <= page.Left + VisibilityClipEpsilon : rect.Left >= page.Right - VisibilityClipEpsilon;
            var onThePagesLines = rect.Bottom > page.Top + VisibilityClipEpsilon && rect.Top < page.Bottom - VisibilityClipEpsilon;
            if (!pastEnd || !onThePagesLines) return;

            // Nothing of it is visible: the whole width is lost, the height it shares with the page is not what is missing.
            RecordIfClipped(word, rect, new Rect(rect.X, rect.Y, 0, rect.Height));
        }

        /// <summary>
        /// Records a word that was drawn but whose visible rect is smaller than its own - the loss
        /// class a content-stream reader cannot see. See <c>PeachPDF.ClippedWord</c>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <paramref name="visible"/> is the caller's ALREADY-intersected copy, so this adds no
        /// geometry work to the paint path - it compares two rects it was handed.
        /// </para>
        /// <para>
        /// The tolerance is deliberately coarse. <see cref="VisibilityClipEpsilon"/> exists to catch
        /// a float-noise zero and is far too tight to mean "materially truncated": at 1e-6 every word
        /// sitting flush against a clip edge would be reported. A sub-point sliver is not a legible
        /// loss, so the threshold is a fraction of a point, and the report carries the full geometry
        /// so what counts as material can be settled by measuring real documents rather than guessed
        /// here.
        /// </para>
        /// </remarks>
        private void RecordIfClipped(CssRect word, Rect drawn, Rect visible)
        {
            const double clippedTolerance = 0.5;

            if (visible.Width >= drawn.Width - clippedTolerance
                && visible.Height >= drawn.Height - clippedTolerance)
            {
                return;
            }

            // Whitespace carries no legible content, and a clipped space is not a defect anyone can
            // see or act on. Excluding it keeps the report about text a reader has lost.
            if (word.IsSpaces) return;

            var text = word.FirstLineText ?? word.Text;
            if (string.IsNullOrEmpty(text)) return;

            container.ClipReport.Words.Add(new ClippedTextEntry(
                text,
                drawn.Width,
                Math.Max(0, Math.Min(visible.Width, drawn.Width)),
                drawn.Height,
                Math.Max(0, Math.Min(visible.Height, drawn.Height))));
        }

        /// <summary>
        /// Draws one word's (or, for a <c>text-overflow</c> truncation, one word's kept substring's)
        /// glyphs at its own position and orientation - the per-word body every ordinary word already
        /// went through, factored out so a truncated word's shorter <paramref name="text"/> can go
        /// through the identical upright/sideways/horizontal dispatch instead of duplicating it.
        /// </summary>
        /// <param name="g">the device to draw into</param>
        /// <param name="box">the box whose writing-mode/text-orientation style governs the dispatch</param>
        /// <param name="word">the source word - its style, font, and (for an ordinary paint) own text</param>
        /// <param name="rect">
        /// the word's own fragment rectangle for an ordinary (untruncated) word; for a partially kept
        /// word, the caller has already repositioned this to where <paramref name="text"/> itself
        /// belongs (its own natural anchor edge doesn't move when a word is shortened - only how much of
        /// it is drawn does).
        /// </param>
        /// <param name="text">the exact string to draw - the full word, or a truncated substring.</param>
        /// <param name="textSize">
        /// only consulted by the horizontal branch (the vertical branches derive their own size from
        /// <paramref name="rect"/>/the text's own per-character measurement).
        /// </param>
        /// <param name="fontOverride">
        /// when set, used instead of <paramref name="word"/>'s own resolved font - a
        /// <c>text-overflow</c> ellipsis glyph is never one of <paramref name="word"/>'s own codepoints,
        /// so it needs its own per-codepoint fallback resolution (<see cref="CssBox.ActualFontForCodepoint"/>)
        /// rather than whatever font happens to cover <paramref name="word"/>'s own script - reusing the
        /// cut word's font for it silently drew nothing when that font's family didn't include a "…"
        /// glyph (e.g. a narrow embedded script subset).
        /// </param>
        /// <param name="logicalText">
        /// <paramref name="text"/>'s true logical-order (pre-bidi-mirroring) source, when known and
        /// different - see <see cref="Canvas.DrawString(string, Font, PaintColor, PaintPoint, Size, double, FontPalette?, ShapeSettings?, string?)"/>.
        /// Null for a truncated/ellipsis <paramref name="text"/> (a caller-kept substring or a synthesized
        /// "…" glyph, neither of which is <paramref name="word"/>'s own full text) and for any word with
        /// no distinct logical-order source to recover.
        /// </param>
        /// <param name="colorOverride">
        /// the colour to draw the glyphs in instead of the style's own - a selection's <c>::selection</c> colour - or null to use the style's
        /// </param>
        /// <param name="effectsStyle">
        /// the style whose <c>text-shadow</c> and text stroke are drawn instead of the style's own - a highlight that changes them - or null to use the style's
        /// </param>
        /// <param name="precededBySeparator">
        /// whether the flow placed a word separator between this word and the one before it on its line
        /// (<see cref="CssRect.PrecededByWordSeparator"/>) - when set, a real space glyph is shown in that
        /// gap ahead of the word itself (see <see cref="PaintWordSeparator"/>).
        /// </param>
        /// <param name="separatorEdge">
        /// for a horizontal word, the edge of the previous word facing the gap
        /// (<see cref="PrecedingWordEdge"/>), where the separator is anchored; null to anchor it against
        /// this word instead
        /// </param>
        /// <param name="snapsThroughTranslation">
        /// whether the translation the canvas is under only puts the page where it sits (<see cref="SnapsThroughTranslation"/>), so the baseline is snapped to the device's pixels through it
        /// </param>
        private static void DrawWordGlyphs(Canvas g, CssBox box, CssRect word, Rect rect, string text, Size textSize, Font? fontOverride = null, string? logicalText = null, bool precededBySeparator = false, SeparatorAnchor? separatorEdge = null, PaintColor? colorOverride = null, CssBox? effectsStyle = null, bool snapsThroughTranslation = false)
        {
            // A word on the target's first formatted line, under a ::first-line rule, uses that
            // resolved shadow box's font/color/letter-spacing instead of the box's own - it was
            // already measured against this same styleSource (see ApplyFirstLineStyleOverride), so
            // word.Top/Height are already consistent with it.
            var styleSource = word.FirstLineStyle ?? box;

            // A fragment drawn with a different font than the box's own ActualFont - a synthesized
            // small-caps run (smaller size) or a per-codepoint fallback face (different metrics) - is
            // top-anchored at the same word.Top (the shared line box's top), so without correction its
            // baseline would sit at a different height than its full-size neighbors'. Shift down by the
            // ascent difference so every fragment's baseline lines up. This is exactly 0 for an ordinary
            // word (font == ActualFont), so it is a no-op there.
            var font = fontOverride ?? CssBox.ResolveWordFont(word, styleSource);
            var baselineAdjust = styleSource.ActualFont.Ascent - font.Ascent;
            var baselineShift = 0.0;

            // A synthesized font-variant-position sub/superscript then moves off that shared baseline by
            // the font's own recommended offset (negative = up, for a superscript). Applied here rather
            // than during layout because CSS Fonts 4 is explicit that these glyphs "have no effect on
            // line-height and other box characteristics" - unlike vertical-align: super, which shifts the
            // whole inline box within its line and does grow the line box.
            if (styleSource.SubSuperscriptSynthesis is { } subSuperscript)
            {
                baselineShift = subSuperscript.BaselineShift;
                baselineAdjust += baselineShift;
            }
            // A word's own resolved script tag/Arabic-family joining forms (CssBox.CharScripts/
            // JoiningForms, sliced per word by AppendWordsFromText) override styleSource's own
            // box-level shaping-feature request - see ResolveWordShapingFeatures.
            var wordFeatures = styleSource.ResolveWordShapingFeatures(word);

            if (box.WritingMode.Value.IsVertical())
            {
                var isUpright = IsUprightWordOrientation(box, word);

                if (word.CombineUpright)
                {
                    PaintCombinedUprightRun(g, text, font, styleSource, rect, baselineAdjust, wordFeatures, logicalText);
                }
                else if (isUpright)
                {
                    if (precededBySeparator)
                        PaintWordSeparator(g, styleSource, word, rect, baselineShift, SeparatorPlacement.Upright, null);
                    PaintUprightVerticalRun(g, word, text, font, styleSource, rect, baselineAdjust, wordFeatures, logicalText);
                }
                else
                {
                    // rect is already the word's true physical (rotated) footprint, set by
                    // CssLayoutEngine.CreateVerticalLineBoxes via WritingModeFrame, which swaps
                    // width/height for a vertical box - so the glyph run's own natural (pre-rotation)
                    // size is that swap undone.
                    var naturalSize = new Size(rect.Height, rect.Width);
                    var rotation = SidewaysRotationFor(rect, box);
                    g.PushTransform(rotation);
                    if (precededBySeparator)
                        PaintWordSeparator(g, styleSource, word, new Rect(0, 0, naturalSize.Width, naturalSize.Height), baselineShift, SeparatorPlacement.Inline, null);
                    if (IsDrawnSpaced(word, text, styleSource))
                    {
                        // Measured with the spacing (CssLayoutEngine's sideways natural size), so drawn with it, in the run's own unrotated frame.
                        DrawSpacedRun(g, styleSource, effectsStyle ?? styleSource, font, text, logicalText, 0, baselineAdjust, naturalSize.Height, wordFeatures, colorOverride, sideways: true);
                        g.PopTransform();
                        return;
                    }
                    g.DrawString(text, font, colorOverride ?? styleSource.ActualTextFillColor, new PaintPoint(0, baselineAdjust), naturalSize,
                        styleSource.ActualLetterSpacing, styleSource.ActualFontPalette, wordFeatures, logicalText);
                    PaintTextStroke(g, effectsStyle ?? styleSource, font, text, new PaintPoint(0, baselineAdjust), wordFeatures);
                    PaintTextEmphasis(g, styleSource, text, new PaintPoint(0, baselineAdjust), naturalSize, wordFeatures, font, vertical: true);
                    g.PopTransform();
                }
            }
            else
            {
                if (precededBySeparator)
                    PaintWordSeparator(g, styleSource, word, rect, baselineShift, SeparatorPlacement.Inline, separatorEdge);
                var wordTop = rect.Y + baselineAdjust;
                // A browser puts a line of text on a whole device pixel vertically, so the same text reads alike wherever the layout above it left it
                // (a flex item centered at a half pixel, a box after a fractional line height). Opt-in with the rest of the pixel snapping.
                if (box.HtmlContainer is { SnapBoxDecorationsToCssPixels: true })
                    wordTop = snapsThroughTranslation ? DecorationPixelSnapping.SnapBaselineUnderTranslation(g, wordTop, font.Ascent) : DecorationPixelSnapping.SnapBaseline(g, wordTop, font.Ascent);
                if (IsDrawnSpaced(word, text, styleSource))
                {
                    DrawSpacedRun(g, styleSource, effectsStyle ?? styleSource, font, text, logicalText, rect.X, wordTop, textSize.Height, wordFeatures, colorOverride);
                    return;
                }

                var wordPoint = new PaintPoint(rect.X, wordTop);
                PaintTextShadows(g, effectsStyle ?? styleSource, font, text, wordPoint, textSize, wordFeatures, logicalText);
                g.DrawString(text, font, colorOverride ?? styleSource.ActualTextFillColor, wordPoint, textSize, styleSource.ActualLetterSpacing, styleSource.ActualFontPalette, wordFeatures, logicalText);
                PaintTextStroke(g, effectsStyle ?? styleSource, font, text, wordPoint, wordFeatures);
                PaintTextEmphasis(g, styleSource, text, wordPoint, textSize, wordFeatures, font);
            }
        }

        /// <summary>
        /// Draws a horizontal word that holds word separators (a space <c>white-space: pre</c> keeps, a no-break space) under a non-zero
        /// <c>word-spacing</c>: one run per piece ending in a separator, each moved along by the spacing every separator before it adds
        /// (CSS Text 3 §7.1), which is how the word was measured (<see cref="CssBox.WordSeparatorSpacing"/>). A canvas draws a run with one
        /// letter spacing for every glyph and has no separate word spacing, so the gap is made by where each piece starts.
        /// </summary>
        /// <param name="g">the canvas</param>
        /// <param name="styleSource">the style the word was measured with</param>
        /// <param name="effects">the style whose shadows and stroke to draw</param>
        /// <param name="font">the word's font</param>
        /// <param name="text">the word's text, in visual order</param>
        /// <param name="logicalText">its logical-order text when that differs, positionally aligned with <paramref name="text"/></param>
        /// <param name="x">the word's left edge</param>
        /// <param name="top">the top its glyphs are drawn from</param>
        /// <param name="height">the word's height</param>
        /// <param name="features">the word's shaping features</param>
        /// <param name="colorOverride">a fill color to draw instead of the style's own</param>
        /// <param name="sideways">whether the run is drawn turned sideways in a vertical writing mode, which draws no shadows and marks emphasis for vertical text, as the unspaced run does</param>
        private static void DrawSpacedRun(Canvas g, CssBox styleSource, CssBox effects, Font font, string text, string? logicalText, double x, double top,
            double height, ShapeSettings features, PaintColor? colorOverride, bool sideways = false)
        {
            var letterSpacing = styleSource.ActualLetterSpacing;
            foreach (var (piece, pieceLogical, offset, width) in SpacedPieces(g, styleSource, font, text, logicalText, features))
            {
                var point = new PaintPoint(x + offset, top);
                var size = new Size(width, height);
                if (!sideways)
                    PaintTextShadows(g, effects, font, piece, point, size, features, pieceLogical);
                g.DrawString(piece, font, colorOverride ?? styleSource.ActualTextFillColor, point, size, letterSpacing, styleSource.ActualFontPalette, features, pieceLogical);
                PaintTextStroke(g, effects, font, piece, point, features);
                PaintTextEmphasis(g, styleSource, piece, point, size, features, font, vertical: sideways);
            }
        }

        /// <summary>
        /// Whether <paramref name="word"/> measures no width only because a negative <c>word-spacing</c> on its separators took its width to zero
        /// (<see cref="CssBox.WithWordSeparatorSpacing"/>): its letters are drawn overlapping, so it is not culled as an empty word.
        /// </summary>
        private static bool IsCollapsedByNegativeWordSpacing(CssRect word, CssBox box)
        {
            var styleSource = word.FirstLineStyle ?? box;
            return word.Width <= VisibilityClipEpsilon && styleSource.ActualAddedWordSpacing < 0
                && (word.FirstLineText ?? word.Text) is { Length: > 0 } text && IsDrawnSpaced(word, text, styleSource);
        }

        /// <summary>
        /// Whether <paramref name="word"/>, drawn as <paramref name="text"/> in <paramref name="styleSource"/>, is drawn in pieces by
        /// <see cref="DrawSpacedRun"/>: it holds a word separator, <c>word-spacing</c> adds to it, and it holds no tab (white space, with nothing to draw).
        /// </summary>
        internal static bool IsDrawnSpaced(CssRect word, string text, CssBox styleSource) =>
            styleSource.ActualAddedWordSpacing != 0 && CssBox.HasWordSeparator(text) && !CssBox.HoldsTab(word);

        /// <summary>
        /// Splits <paramref name="text"/> into the pieces <see cref="DrawSpacedRun"/> draws: each ends in a word separator (but the last), and starts
        /// <c>Offset</c> along from the word's start, which is the pieces before it plus the <c>word-spacing</c> each of their separators adds.
        /// </summary>
        /// <remarks>
        /// Each piece is shaped on its own, so a kerning pair across a separator is lost, and a contextual form (Arabic joining) does not see past it.
        /// A separator is a space or a word divider, across which fonts seldom kern or join; drawing the run whole would need a canvas call with a
        /// separate word spacing, which the <c>Canvas</c> does not have.
        /// </remarks>
        /// <param name="g">the canvas measuring the pieces</param>
        /// <param name="styleSource">the style the word was measured with</param>
        /// <param name="font">the word's font</param>
        /// <param name="text">the word's text, in visual order</param>
        /// <param name="logicalText">its logical-order text, positionally aligned with <paramref name="text"/>, or null</param>
        /// <param name="features">the word's shaping features</param>
        internal static IEnumerable<(string Piece, string? Logical, double Offset, double Width)> SpacedPieces(Canvas g, CssBox styleSource, Font font,
            string text, string? logicalText, ShapeSettings features)
        {
            var added = styleSource.ActualAddedWordSpacing;
            var letterSpacing = styleSource.ActualLetterSpacing;
            var offset = 0.0;
            var start = 0;
            while (start < text.Length)
            {
                var separator = WordSeparators.IndexOf(text.AsSpan(start), out var separatorLength);
                var end = separator < 0 ? text.Length : start + separator + separatorLength;
                var piece = text[start..end];
                var pieceLogical = logicalText is { Length: var n } && n == text.Length ? logicalText[start..end] : null;
                var width = g.MeasureString(piece, font, features).Width;
                if (letterSpacing != 0)
                    width += g.CountShapedGlyphs(piece, font, features) * letterSpacing;

                yield return (piece, pieceLogical, offset, width);

                offset += width + (separator < 0 ? 0 : added);
                start = end;
            }
        }

        /// <summary>
        /// Paints a <c>text-combine-upright</c> cell: the whole run drawn horizontally in the one-em square <paramref name="rect"/> reserves,
        /// squeezed in the inline direction when it is wider than the em (CSS Writing Modes 4 section 9.1) and centred across the column.
        /// </summary>
        private static void PaintCombinedUprightRun(Canvas g, string text, Font font, CssBox styleSource, Rect rect, double baselineAdjust,
            ShapeSettings wordFeatures, string? logicalText)
        {
            var size = g.MeasureString(text, font, wordFeatures);
            var em = font.Size;
            var scale = size.Width > em && size.Width > 0 ? em / size.Width : 1.0;
            var drawn = size.Width * scale;

            // Centred in the cell: across the column, and along it (the cell is one em tall).
            var x = rect.X + Math.Max(0, (rect.Width - drawn) / 2);
            var y = rect.Y + (rect.Height - size.Height) / 2;

            if (scale < 1.0)
            {
                // Scale about the cell's own left edge so the squeezed run starts where it is drawn.
                g.PushTransform(Matrix3x2.CreateScale((float)scale, 1f, new Vector2((float)x, (float)y)));
            }

            g.DrawString(text, font, styleSource.ActualTextFillColor, new PaintPoint(x, y), size, styleSource.ActualLetterSpacing,
                styleSource.ActualFontPalette, wordFeatures, logicalText);

            if (scale < 1.0)
                g.PopTransform();
        }

        /// <summary>Which axis <see cref="PaintWordSeparator"/> advances along.</summary>
        private enum SeparatorPlacement
        {
            /// <summary>Along x: a horizontal word, or a sideways word inside its own rotation.</summary>
            Inline,

            /// <summary>Down the column: an upright vertical run, drawn one character per call.</summary>
            Upright,
        }

        /// <summary>
        /// Shows the word separator in front of <paramref name="word"/> as a real space glyph, so a reader
        /// taking the text in content-stream order recovers the word break (ISO 32000-1 §14.8.2.5,
        /// "Identifying Word Breaks"). The separator was laid out as a bare advance between two
        /// independently drawn words; without a glyph, everything that does not rebuild gaps from glyph
        /// positions - full-text indexers, copy and paste in simpler viewers - ran the words together.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A space glyph has no ink, so this changes nothing on the page. It is drawn in the gap the
        /// layout already reserved, where a browser's own text run has it: flush against the word that
        /// logically precedes it (<paramref name="edge"/>), with whatever the gap holds beyond the
        /// glyph's own advance - justification, <c>word-spacing</c>, an inline box's padding - after it.
        /// Anchored the other way, against the following word, the extra width sat in front of the
        /// space, and extractors that rebuild a space from a wide gap (pypdf) read two. Anchored at the
        /// previous word's end, it continues that word's own text run exactly, so the PDF writer shows it
        /// inside the word's text-showing operator rather than as one of its own. A horizontal
        /// separator is anchored there only when its predecessor was the last word drawn, under the
        /// same transform (see <see cref="PrecedingWordEdge"/>); otherwise, and in vertical text, it is
        /// drawn flush against the word on the side its predecessor would be: the start edge for a
        /// left-to-right word, the end edge for a right-to-left one (odd <see cref="CssRect.BidiLevel"/>).
        /// Where the direction changes across the gap and the predecessor was drawn, the glyph is
        /// anchored to that predecessor on the side the line runs toward; with no such anchor the word's own level can
        /// pick the wrong side, and the glyph sits at the far edge of the word instead of in the visual gap, while the
        /// content-stream order stays right. It is drawn before the word, so the content stream reads
        /// <c>word␠word</c> in logical order.
        /// </para>
        /// <para>
        /// Whether to draw it at all is the flow's own record, <see cref="CssRect.PrecededByWordSeparator"/>:
        /// set exactly where the flow added a separator's advance, never for the word that opens a line
        /// (css-text-3 phase II removed that space). Preserved white space is a word of its own and paints
        /// its own glyphs; a collapsible space in front of it still gets its glyph here, because the line
        /// holds both.
        /// </para>
        /// <para>
        /// The glyph comes from the primary font of the box that measured the gap
        /// (<see cref="CssRect.WordSeparatorStyle"/>, via <see cref="CssUtils.WhiteSpace"/>) - the
        /// previous word's box for its own trailing space, the enclosing box for a white-space-only
        /// inline box - so it fills the gap it was measured for even where the font size changes across
        /// it. Its colour and <c>letter-spacing</c> are the previous word's: neither shows on an inkless
        /// glyph, and matching them keeps the PDF writer from switching text state for it. That is that
        /// box's, or on a <c>::first-line</c> the first-line style's, which every word of the line is
        /// drawn in - the box that measured a white-space-only inline box's gap is the real box, not
        /// its first-line counterpart.
        /// A font without a space glyph gets none, since drawing a missing glyph would show a
        /// .notdef box (and fail PDF/A outright). With a negative <c>word-spacing</c> the gap is narrower
        /// than the glyph's advance, and the glyph overlaps the previous word by the difference.
        /// </para>
        /// </remarks>
        /// <param name="g">the device to draw into</param>
        /// <param name="styleSource">the box (or <c>::first-line</c> shadow box) the word is styled from</param>
        /// <param name="word">the word the separator precedes</param>
        /// <param name="rect">
        /// the word's own extent in the space the separator is drawn in: its physical rectangle, or - for
        /// a sideways word - its natural rectangle inside the rotation <see cref="SidewaysRotation"/> sets up
        /// </param>
        /// <param name="baselineShift">a synthesized sub/superscript's baseline offset, else 0</param>
        /// <param name="placement">which axis the word advances along</param>
        /// <param name="edge">
        /// the previous word's edge facing the gap, for an <see cref="SeparatorPlacement.Inline"/> separator
        /// anchored there; null to anchor it against <paramref name="rect"/>
        /// </param>
        private static void PaintWordSeparator(Canvas g, CssBox styleSource, CssRect word, Rect rect, double baselineShift, SeparatorPlacement placement, SeparatorAnchor? edge)
        {
            var separatorStyle = word.WordSeparatorStyle ?? styleSource;
            var font = separatorStyle.ActualSpaceFont;
            if (!font.HasGlyph(new Rune(' '))) return;

            var advance = font.GetWhitespaceWidth(g);
            var rightToLeft = edge?.RightToLeft ?? (word.BidiLevel & 1) == 1;

            var (point, size) = placement switch
            {
                SeparatorPlacement.Upright => (
                    new PaintPoint(rect.X + Math.Max(0, (rect.Width - advance) / 2),
                        (rightToLeft ? rect.Bottom : rect.Y - advance) + baselineShift),
                    new Size(advance, advance)),
                // Placed by baseline, not by top edge: the separator's font is the one that measured
                // the gap and can be larger or smaller than the word's, whose baseline sits at
                // rect.Y + its own box font's ascent.
                _ => (
                    new PaintPoint(rightToLeft ? (edge?.Edge ?? rect.Right + advance) - advance : edge?.Edge ?? rect.X - advance,
                        rect.Y + styleSource.ActualFont.Ascent - font.Ascent + baselineShift),
                    new Size(advance, font.Height)),
            };

            var stateSource = word.FirstLineStyle ?? separatorStyle;
            g.DrawString(" ", font, stateSource.ActualTextFillColor, point, size, stateSource.ActualLetterSpacing);
        }

        /// <summary>
        /// Whether <paramref name="word"/> paints upright (stacked top-to-bottom, one reading orientation
        /// per character) rather than rotated 90° as one horizontal run - <paramref name="box"/>'s own
        /// <c>text-orientation</c> forces one answer for every word (<c>upright</c>/<c>sideways</c>), and
        /// its default (<c>mixed</c>) defers to <paramref name="word"/>'s own per-fragment classification
        /// (<see cref="CssRect.IsUprightOrientation"/> - <c>CssBox.AddWord</c>/<c>EmitPerCodepointFragments</c>
        /// already split a word into maximal same-orientation runs, so this is a real per-fragment fact
        /// here, not a guess). Shared by <see cref="DrawWordGlyphs"/> (which orientation to paint) and
        /// <see cref="BuildTextClipPath"/> (which glyph-outline geometry a <c>background-clip: text</c>
        /// layer under a vertical writing mode has to build, issue #1123) so the two can never disagree
        /// about which run is upright.
        /// </summary>
        private static bool IsUprightWordOrientation(CssBox box, CssRect word) =>
            box.EffectiveTextOrientation switch
            {
                TextOrientation.Upright => true,
                TextOrientation.Sideways => false,
                _ => word.IsUprightOrientation
            };

        /// <summary>
        /// Paints an upright (unrotated) run within a vertical writing mode - one or more codepoints
        /// classified <see cref="PeachDrawing.Text.Unicode.VerticalOrientationClass.U"/>/
        /// <see cref="PeachDrawing.Text.Unicode.VerticalOrientationClass.Tu"/> (<see cref="CssRect.IsUprightOrientation"/>),
        /// stacked top-to-bottom down <paramref name="rect"/>'s
        /// own physical extent rather than rotated to fill it, since - unlike a rotated run, which is one
        /// natural horizontal glyph run reoriented as a whole (<see cref="SidewaysRotation"/>) - upright
        /// text has no single natural horizontal layout to reuse: each character keeps its own reading
        /// orientation and simply advances along the column instead of along a line.
        /// </summary>
        /// <remarks>
        /// When <paramref name="font"/> carries real OpenType vertical metrics
        /// (<see cref="Font.HasVerticalMetrics"/>, backed by <c>vhea</c>/<c>vmtx</c> - issue #770), each
        /// character's own down-the-column advance is its real <see cref="Font.GetVerticalAdvance"/>.
        /// Otherwise each character's advance is <paramref name="font"/>'s own line height (ascender +
        /// descender), the exact same basis <see cref="CssLayoutEngine.NaturalWordSize"/> already
        /// reserved this run's own <paramref name="rect"/> extent from - both branches must stay in
        /// lockstep with that method's own gate on the same <see cref="Font.HasVerticalMetrics"/> flag,
        /// or layout's reservation and paint's actual step disagree. The line-height fallback is
        /// deliberately not each character's individually-measured horizontal advance width
        /// (<see cref="CssLayoutEngine.MeasureUprightRunCharacters"/>'s own per-character <c>Size</c>,
        /// still used below for cross-axis centering only): <see cref="Canvas.DrawString(string, Font, PaintColor, PaintPoint, Size, double, FontPalette?, ShapeSettings?)"/> always
        /// renders a glyph across the font's full line-height span from its anchor regardless of that
        /// glyph's own advance width, so stepping by a narrower advance (a real CJK codepoint can
        /// measure a materially narrower hmtx advance than its font's line height) visibly overlapped
        /// each character with the next, and overran into whatever followed once the run finished. Each
        /// character is centered across the column (<paramref name="rect"/>'s own thickness) rather than
        /// left-aligned, matching CJK vertical typesetting convention.
        ///
        /// A real <c>vmtx</c> advance is legitimately, routinely *smaller* than the font's line height (a
        /// CJK vertical font typically advances by one em; ascent+descent is usually well over one em) -
        /// so once real metrics make the per-character step narrower than <see cref="Font.Height"/>
        /// again, <see cref="Canvas.DrawString(string, Font, PaintColor, PaintPoint, Size, double, FontPalette?, ShapeSettings?)"/>'s own "always paints a full line-height-tall span"
        /// behavior reintroduces precisely the bleed-into-the-next-character overlap the line-height
        /// fallback above exists to avoid, unless each character's paint is confined to its own reserved
        /// cell. <see cref="Canvas.PushClip(Rect)"/>/<see cref="Canvas.PopClip"/> around each
        /// <see cref="Canvas.DrawString(string, Font, PaintColor, PaintPoint, Size, double, FontPalette?, ShapeSettings?)"/> call does exactly that when real metrics are in play; the
        /// line-height fallback needs no clip, since its advance already equals the full painted span by
        /// construction.
        ///
        /// When <paramref name="font"/> additionally carries a real <c>VORG</c> table
        /// (<see cref="Font.HasVerticalOrigin"/> - issue #775), the anchor is nudged by
        /// <see cref="Font.GetVerticalOriginY"/> instead of staying at the plain top-of-cell position:
        /// <see cref="Canvas.DrawString(string, Font, PaintColor, PaintPoint, Size, double, FontPalette?, ShapeSettings?)"/> always renders <paramref name="font"/>'s baseline at
        /// <c>point.Y + font.Ascent</c> (traced through <c>PdfGraphicsRenderer.DrawString</c>'s own
        /// <c>cyAscent</c> shift, which uses the exact same <c>Ascender</c> field <see cref="Font.Ascent"/>
        /// is built from), while the OpenType spec defines a glyph's vertical origin as a baseline-relative,
        /// Y-up design-space coordinate - so placing that origin at this cell's own pen position
        /// (<c>rect.Y + offset</c>, the same position the advance/clip above already treat as "where this
        /// glyph's vertical origin belongs," per the spec's own "advance height starts from the vertical
        /// origin" wording) means solving <c>point.Y + Ascent = (rect.Y+offset) + originY</c> for
        /// <c>point.Y</c>: <c>y = (rect.Y+offset) + (originY - Ascent)</c>, added, not subtracted. (An
        /// earlier attempt at this exact shift used the opposite sign and was reverted for visibly
        /// cropping every glyph - the derivation above is what the corrected version follows.) Gated on
        /// <see cref="Font.HasVerticalOrigin"/> rather than <see cref="Font.HasVerticalMetrics"/>
        /// because a font with vmtx/vhea but no real VORG only offers <c>vhea.ascent</c> as a Y fallback,
        /// a value not designed to mean "vertical origin" the way a real VORG entry is - extending this
        /// shift to that weaker signal is out of scope here.
        ///
        /// The clip window itself is deliberately **not** shifted along with the anchor - it stays pinned
        /// to <c>[rect.Y + offset, +advance]</c>, the same unshifted per-cell reservation
        /// <see cref="CssLayoutEngine.NaturalWordSize"/> computed at layout time. That reservation, not the
        /// origin-adjusted anchor, is what actually prevents this character's ink from bleeding into its
        /// neighbors' cells - shifting the clip to track the anchor would just relocate the bleed risk
        /// (open up the *other* edge) rather than remove it. A real, self-consistent <c>VORG</c> table
        /// keeps a glyph's ink within its own reserved cell once correctly positioned by construction (the
        /// spec's own `vertOriginY = topSideBearing + yMax` definition ties the origin to the ink's own
        /// top edge, and advance is measured downward from that same origin) - confirmed visually (PDFium
        /// and MuPDF) against a deliberately mismatched synthetic fixture whose shift crops only the empty
        /// margin above a glyph's cap-height, never real ink. Do not "fix" this by shifting the clip to
        /// track the anchor without re-verifying against real rendered output first.
        /// </remarks>
        private static void PaintUprightVerticalRun(Canvas g, CssRect word, string text, Font font, CssBox styleSource, Rect rect, double baselineAdjust, ShapeSettings wordFeatures, string? logicalText = null)
        {
            var hasVerticalMetrics = font.HasVerticalMetrics;
            var hasVerticalOrigin = font.HasVerticalOrigin;

            // Each character here paints as its own single-glyph DrawString call (unlike the horizontal/
            // sideways branches' one whole-word call), so the whole-word logicalText (mismatched length
            // against a 1-character text) can't be handed through as-is - CharacterMapInfo.AddShapedText's remap
            // needs a per-character logical source instead. logicalText is already positionally aligned
            // with `text` (see CharacterMapInfo.AddShapedText's own remarks) - the i-th rune painted from `text`
            // corresponds directly to logicalText's i-th rune, no reversal needed here.
            Rune[]? logicalRunes = logicalText != null && logicalText.Length == text.Length && logicalText != text
                ? [.. logicalText.EnumerateRunes()]
                : null;

            var index = 0;
            var uprightPlacements = EnumerateUprightGlyphPlacements(g, text, font, rect, baselineAdjust, styleSource.ActualLetterSpacing,
                UprightSeparatorSpacing(word, text, styleSource), wordFeatures).ToList();
            PaintUprightTextEmphasis(g, styleSource, uprightPlacements);
            foreach (var placement in uprightPlacements)
            {
                var charLogicalText = logicalRunes != null ? logicalRunes[index].ToString() : null;

                // A VORG-shifted anchor can push the painted span past the reserved cell even when the
                // line-height fallback advance is in play (its "advance already equals the full painted
                // span" guarantee assumes an unshifted anchor) - so the clip is needed whenever either
                // real data source is active, not just when HasVerticalMetrics narrowed the advance.
                if (hasVerticalMetrics || hasVerticalOrigin)
                {
                    g.PushClip(new Rect(rect.X, placement.CellTop, rect.Width, placement.Advance));
                    g.DrawString(placement.CharText, font, styleSource.ActualTextFillColor, new PaintPoint(placement.X, placement.Y), placement.CharSize,
                        styleSource.ActualLetterSpacing, styleSource.ActualFontPalette, wordFeatures, charLogicalText);
                    PaintTextStroke(g, styleSource, font, placement.CharText, new PaintPoint(placement.X, placement.Y), wordFeatures);
                    g.PopClip();
                }
                else
                {
                    g.DrawString(placement.CharText, font, styleSource.ActualTextFillColor, new PaintPoint(placement.X, placement.Y), placement.CharSize,
                        styleSource.ActualLetterSpacing, styleSource.ActualFontPalette, wordFeatures, charLogicalText);
                    PaintTextStroke(g, styleSource, font, placement.CharText, new PaintPoint(placement.X, placement.Y), wordFeatures);
                }

                index++;
            }
        }

        /// <summary>
        /// Where each character of an upright vertical run (see <see cref="PaintUprightVerticalRun"/>)
        /// lands - the per-character position/advance math both that paint path and
        /// <see cref="BuildTextClipPath"/>'s glyph-outline union (issue #1123, and its own per-cell
        /// <see cref="GraphicsPath.ClipToRect"/> call for a real-vertical-metrics font, issue #1194)
        /// need, extracted here once so the two can never drift apart on where a character's cell
        /// actually sits.
        /// </summary>
        /// <param name="g">the device used to measure each character</param>
        /// <param name="text">the run's text - each returned placement is one Unicode scalar of it</param>
        /// <param name="font">the run's resolved font</param>
        /// <param name="rect">the run's own physical footprint - the column it stacks down</param>
        /// <param name="baselineAdjust">the ascent correction <see cref="DrawWordGlyphs"/> already resolved for this run's font</param>
        /// <param name="letterSpacing">extra advance added between characters</param>
        /// <param name="separatorSpacing">extra advance added after each word separator (<see cref="UprightSeparatorSpacing"/>)</param>
        /// <param name="wordFeatures">which GSUB features to shape each character with</param>
        /// <returns>
        /// one <see cref="UprightGlyphPlacement"/> per character, in reading order (top to bottom). <c>X</c>/
        /// <c>Y</c> is where that character is drawn from (already centered across the column and shifted by
        /// <paramref name="baselineAdjust"/>, plus a real <c>VORG</c> origin's own offset when the font
        /// carries one); <c>CellTop</c>/<c>Advance</c> is that character's own reserved cell - unshifted,
        /// unlike <c>Y</c> - which is what the clip a real <c>vmtx</c>/<c>VORG</c> font needs is measured
        /// against, not the shifted draw position.
        /// </returns>
        private static IEnumerable<UprightGlyphPlacement> EnumerateUprightGlyphPlacements(
            Canvas g, string text, Font font, Rect rect, double baselineAdjust, double letterSpacing, double separatorSpacing, ShapeSettings wordFeatures)
        {
            var hasVerticalMetrics = font.HasVerticalMetrics;
            var hasVerticalOrigin = font.HasVerticalOrigin;
            double offset = 0;

            foreach (var (charText, rune, charSize) in CssLayoutEngine.MeasureUprightRunCharacters(g, text, font, wordFeatures))
            {
                var cellTop = rect.Y + offset;
                var x = rect.X + Math.Max(0, (rect.Width - charSize.Width) / 2);
                var y = cellTop + baselineAdjust;
                if (hasVerticalOrigin)
                    y += font.GetVerticalOriginY(rune) - font.Ascent;

                var advance = hasVerticalMetrics ? font.GetVerticalAdvance(rune) : font.Height;

                yield return new UprightGlyphPlacement(charText, x, y, charSize, cellTop, advance);

                offset += advance + letterSpacing;
                if (separatorSpacing != 0 && WordSeparators.Contains(charText))
                    offset += separatorSpacing;
            }
        }

        /// <summary>
        /// What <c>word-spacing</c> adds after each word separator of <paramref name="word"/> drawn upright (CSS Text 3 §7.1), which is how
        /// <c>CssLayoutEngine.NaturalWordSize</c> measured its column: the declared amount, or zero for a word that is not drawn spaced
        /// (<see cref="IsDrawnSpaced"/>).
        /// </summary>
        private static double UprightSeparatorSpacing(CssRect word, string text, CssBox styleSource) =>
            IsDrawnSpaced(word, text, styleSource) ? styleSource.ActualAddedWordSpacing : 0;

        /// <summary>One character's resolved position within an upright vertical run - see <see cref="EnumerateUprightGlyphPlacements"/>.</summary>
        private readonly record struct UprightGlyphPlacement(string CharText, double X, double Y, Size CharSize, double CellTop, double Advance);

        /// <summary>
        /// The matrix that rotates a glyph run 90° clockwise from its natural (horizontal) orientation so
        /// it exactly fills <paramref name="physicalFootprint"/> - the proven rotate-about-a-point
        /// mechanism <c>SvgRenderer.PaintGlyphs</c> already uses for arbitrary angles
        /// (<c>PushTransform</c>/draw at the natural origin/<c>PopTransform</c>), specialized to the one
        /// fixed angle and target-rect shape vertical text needs, rather than forcing the two together:
        /// SVG rotates an arbitrary angle around a point it already has: this always rotates 90° to fill a
        /// footprint it is handed instead, a different enough shape that sharing more than the underlying
        /// <see cref="Canvas.PushTransform"/> primitive would cost more than it saves.
        /// </summary>
        /// <remarks>
        /// Derivation: rotating a natural top-left-origin box of size (w, h) by 90° clockwise
        /// ((x, y) → (-y, x), the same convention CSS <c>rotate(90deg)</c> uses in a Y-down space) sends
        /// its corners to X ∈ [-h, 0], Y ∈ [0, w] - i.e. a box of the swapped size (h, w), whose own
        /// top-left corner is the rotated image of the natural box's bottom-left corner, (0, h) ↦ (-h, 0).
        /// Translating that corner onto <paramref name="physicalFootprint"/>'s own top-left
        /// (<c>X</c>, <c>Y</c>) is what <c>OffsetX</c>/<c>OffsetY</c> below do; drawing then happens at the
        /// natural, untranslated origin, exactly as <c>SvgRenderer.PaintGlyphs</c> already does.
        /// </remarks>
        private static Matrix3x2 SidewaysRotation(Rect physicalFootprint) =>
            new(0, 1, -1, 0, (float)(physicalFootprint.X + physicalFootprint.Width), (float)physicalFootprint.Y);

        /// <summary>
        /// <see cref="SidewaysRotation"/> for the glyphs of <paramref name="box"/>: 90° clockwise, except under
        /// <c>writing-mode: sideways-lr</c> (CSS Writing Modes 4 section 5.1), where the glyphs are turned 90° counter-clockwise so the
        /// text reads bottom to top with the tops of the letters to the left. Natural (x, y) then lands at
        /// (<c>rect.X + y</c>, <c>rect.Bottom - x</c>).
        /// </summary>
        private static Matrix3x2 SidewaysRotationFor(Rect physicalFootprint, CssBox box) =>
            box.WritingMode.Value == WritingMode.SidewaysLr
                ? new Matrix3x2(0, -1, 1, 0, (float)physicalFootprint.X, (float)(physicalFootprint.Y + physicalFootprint.Height))
                : SidewaysRotation(physicalFootprint);

        /// <summary>
        /// Paints a <c>leader()</c> content-list item (css-content-3 §6) - the "Chapter One ..........
        /// 12" table-of-contents idiom's fill. <see cref="LeaderKind.Dotted"/>/<see cref="LeaderKind.Custom"/>
        /// tile the pattern unit as real glyphs in <paramref name="styleSource"/>'s own font (matching
        /// what typing the literal characters would look like - a real UA's own rendering - rather than a
        /// dashed pen line, whose gaps are drawn at underline position/spacing, not baseline-anchored
        /// glyph spacing). <see cref="LeaderKind.Solid"/> is drawn as one continuous filled rule instead of
        /// tiled underscores, which would show font-dependent gaps a real continuous rule never has.
        /// <see cref="LeaderKind.Space"/> paints nothing - an invisible reserved gap, as its name implies.
        /// </summary>
        private static void PaintLeader(Canvas g, CssBox styleSource, CssRectLeader leader, Rect rect)
        {
            if (leader.Kind == LeaderKind.Space || rect.Width <= 0) return;

            var font = styleSource.ActualFont;

            if (leader.Kind == LeaderKind.Solid)
            {
                var thickness = Math.Max(1d, font.Height / 12d);
                var y = Math.Round(rect.Y + font.UnderlineOffset);
                using var brush = g.GetSolidBrush(styleSource.ActualTextFillColor);
                g.DrawRectangle(brush, rect.X, y, rect.Width, thickness);
                return;
            }

            var unit = leader.Kind == LeaderKind.Custom ? leader.CustomPattern : ".";
            if (string.IsNullOrEmpty(unit)) return;

            var unitWidth = g.MeasureString(unit, font, styleSource.ActualTextShapingFeatures).Width;
            if (unitWidth <= 0) return;

            var repeatCount = (int)(rect.Width / unitWidth);
            if (repeatCount <= 0) return;

            var tiled = new StringBuilder(unit.Length * repeatCount);
            for (var i = 0; i < repeatCount; i++) tiled.Append(unit);

            g.DrawString(tiled.ToString(), font, styleSource.ActualTextFillColor, new PaintPoint(rect.X, rect.Y),
                new Size(rect.Width, rect.Height), styleSource.ActualLetterSpacing, styleSource.ActualFontPalette,
                styleSource.ActualTextShapingFeatures);
        }
    }
}
