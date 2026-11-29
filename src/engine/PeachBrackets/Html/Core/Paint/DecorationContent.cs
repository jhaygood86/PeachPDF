using PeachBrackets.Css;
using PeachDrawing.Core;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Fragmentation;
using PeachBrackets.Html.Fragments;
using PeachBrackets.Html.Utils;
using System.Collections.Generic;

namespace PeachBrackets.Html.Paint
{
    /// <summary>
    /// One laid-out word a decoration line passes over, as
    /// <see cref="DecorationContent.InkWordsOn"/> hands it to <c>text-decoration-skip-ink</c>.
    /// </summary>
    /// <param name="Rect">the word's rectangle, in fragmentainer-local coordinates</param>
    /// <param name="Word">the word itself — the source of its text and per-word shaping facts</param>
    /// <param name="Owner">the box whose style the word is drawn with</param>
    internal readonly record struct DecorationWord(Rect Rect, CssRect Word, CssBox Owner);

    /// <summary>
    /// What a text decoration line needs to know about the content it covers: the area to draw over, the
    /// atomic inlines to break around, and the words whose ink it may have to skip — all gathered in one
    /// walk of the fragment subtree, per line box.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The content comes from the <b>fragment tree</b>, not the box tree, so a box broken across pages
    /// decorates exactly the lines that landed on the page being painted, with no coordinate mapping —
    /// fragment rectangles are already fragmentainer-local.
    /// </para>
    /// <para>
    /// Line membership is read back off <see cref="CssLineBox.Words"/> rather than recorded during the
    /// walk, because a <see cref="CssRect"/> does not know which line box holds it. Only words the walk
    /// actually reached are returned, so a line shared with content outside the decorated subtree
    /// contributes just the part that belongs to it.
    /// </para>
    /// </remarks>
    internal sealed class DecorationContent
    {
        private readonly Dictionary<CssLineBox, Rect> _spans = [];
        private readonly Dictionary<CssLineBox, List<DecorationInterval>> _exclusions = [];
        private readonly Dictionary<CssRect, DecorationWord> _words;
        private readonly List<CssLineBox> _order = [];

        private DecorationContent()
        {
            _words = [];
        }

        /// <summary>
        /// The line boxes that carry a span, in the order they were first reached, so painting is
        /// deterministic. Empty when <see cref="Of"/> was asked for exclusions and ink only.
        /// </summary>
        internal IReadOnlyList<CssLineBox> Order => _order;

        /// <summary>
        /// Walks <paramref name="fragment"/>'s children and collects what a decoration on
        /// <paramref name="fragment"/>'s own box needs.
        /// </summary>
        /// <param name="fragment">the decorating box's fragment</param>
        /// <param name="collectSpans">
        /// whether the walk also unions each line's content into a span. True for a block container,
        /// whose own single rectangle is its border box and so cannot be the decoration area
        /// (css-text-decor-3 §2.4). False for an inline box, whose own per-line rectangles already
        /// <i>are</i> the spans — there, only the exclusions and the ink have to be found.
        /// </param>
        /// <param name="skip">what <c>text-decoration-skip</c> keeps the line off: atomic inlines, spaces, the box decoration of inline boxes</param>
        internal static DecorationContent Of(BoxFragment fragment, bool collectSpans, DecorationSkips skip = DecorationSkips.Objects)
        {
            var content = new DecorationContent { _skip = skip };

            foreach (var child in fragment.Children)
            {
                content.Collect(child, collectSpans);
            }

            // An inline box's own words sit on its own fragment rather than a child's, and they are as
            // much "the content the line covers" as a descendant's are.
            content.CollectWords(fragment);

            if ((skip & (DecorationSkips.Spaces | DecorationSkips.LeadingSpaces | DecorationSkips.TrailingSpaces)) != 0)
                content.RecordSpaceExclusions();

            return content;
        }

        private DecorationSkips _skip = DecorationSkips.Objects;

        /// <summary>
        /// <c>text-decoration-skip: spaces</c> (or <c>leading-spaces</c>/<c>trailing-spaces</c>): the gaps between the words of a line, and any
        /// word made only of white space, are ranges no decoration line crosses. The leading and trailing partial keywords take only the
        /// white-space words at the start or end of the line.
        /// </summary>
        private void RecordSpaceExclusions()
        {
            var all = (_skip & DecorationSkips.Spaces) != 0;
            var lines = new HashSet<CssLineBox>();
            foreach (var word in _words.Keys)
            {
                if (word.Line is { } line) lines.Add(line);
            }

            foreach (var line in lines)
            {
                var words = InkWordsOn(line);
                if (words is null) continue;

                var firstContent = -1;
                var lastContent = -1;
                for (var i = 0; i < words.Count; i++)
                {
                    if (string.IsNullOrWhiteSpace(words[i].Word.Text)) continue;
                    if (firstContent < 0) firstContent = i;
                    lastContent = i;
                }

                for (var i = 0; i < words.Count; i++)
                {
                    var isSpaceWord = string.IsNullOrWhiteSpace(words[i].Word.Text);
                    var leading = isSpaceWord && (firstContent < 0 || i < firstContent);
                    var trailing = isSpaceWord && i > lastContent;

                    if (isSpaceWord && (all || ((_skip & DecorationSkips.LeadingSpaces) != 0 && leading)
                                        || ((_skip & DecorationSkips.TrailingSpaces) != 0 && trailing)))
                    {
                        AddExclusion(line, new DecorationInterval(words[i].Rect.Left, words[i].Rect.Right));
                    }

                    if (all && i + 1 < words.Count && words[i + 1].Rect.Left > words[i].Rect.Right)
                        AddExclusion(line, new DecorationInterval(words[i].Rect.Right, words[i + 1].Rect.Left));
                }
            }
        }

        private void AddExclusion(CssLineBox line, DecorationInterval interval)
        {
            if (_exclusions.TryGetValue(line, out var list))
                list.Add(interval);
            else
                _exclusions.Add(line, [interval]);
        }

        /// <summary>The union rectangle collected for <paramref name="line"/>.</summary>
        internal Rect SpanOf(CssLineBox line) => _spans[line];

        /// <summary>
        /// The x-ranges on <paramref name="line"/> that no decoration line may cross — the margin boxes
        /// of the atomic inlines on it. Null when there are none, which is the common case.
        /// </summary>
        internal IReadOnlyList<DecorationInterval>? ExclusionsFor(CssLineBox line) =>
            _exclusions.GetValueOrDefault(line);

        /// <summary>
        /// The words of <paramref name="line"/> that this walk reached, in line order — what
        /// <c>text-decoration-skip-ink</c> measures ink across. Null when the line holds no word this
        /// walk collected, so the caller can skip the whole measurement.
        /// </summary>
        internal IReadOnlyList<DecorationWord>? InkWordsOn(CssLineBox? line)
        {
            if (line is null || _words.Count == 0) return null;

            List<DecorationWord>? words = null;

            foreach (var word in line.Words)
            {
                if (_words.TryGetValue(word, out var placed))
                {
                    (words ??= []).Add(placed);
                }
            }

            return words;
        }

        /// <summary>
        /// The alphabetic baseline the words of <paramref name="line"/> sit on, in the same
        /// fragmentainer-local space as every rectangle here, or null when the line holds no word that
        /// sits on it. Measured in layout's own convention - a whole <see cref="Font.Ascent"/> below each
        /// word's rectangle - so the caller applies its own font's ascent rounding to reach the baseline
        /// the glyphs are painted on.
        /// </summary>
        /// <param name="line">the line box whose baseline is wanted</param>
        /// <param name="decoratingBox">
        /// the box whose decoration is being painted. The walk for a vertical-align shift stops below it,
        /// because its own <c>vertical-align</c> positions the decorating box on <i>its</i> parent's line -
        /// it does not move this line's words off the baseline they share. A table cell is the case that
        /// makes the distinction load-bearing: the UA stylesheet gives it <c>vertical-align: middle</c>,
        /// which centers the cell's content block inside the cell without tilting any line inside it.
        /// </param>
        /// <remarks>
        /// <para>
        /// This is measured from the words rather than taken from <see cref="CssLineBox.BaselineY"/>
        /// deliberately. Paint's contract is the fragment tree, and the word rectangles in it are what
        /// <c>DrawString</c> is actually handed, so a baseline derived from them is the one on the page by
        /// construction. <c>BaselineY</c> is layout's own record and can disagree with it - inside a
        /// vertically-centered table cell it is short by the centering offset, because the cell's content
        /// moved after the line closed.
        /// </para>
        /// <para>
        /// A word raised or lowered by <c>vertical-align</c> is not on this baseline and is skipped;
        /// a superscript is the common case. That is the one part of this that the spec states outright:
        /// <see href="https://www.w3.org/TR/css-text-decor-3/#text-underline-position-property">css-text-decor-3
        /// §2.5</see> says a UA "<i>must</i> adjust line positions to match the shifted metrics of
        /// decorating boxes shifted with <c>vertical-align</c> values other than <c>baseline</c> ... but
        /// <i>must not</i> adjust the line position or thickness in response to descendants of a
        /// decorating box that are so styled". Both halves fall out of where the walk stops: a shift on
        /// the decorating box itself has already moved these words, so the baseline follows it, while a
        /// shift below it excludes that word and leaves the line where the rest of the text is. Every word that remains reports the same baseline however
        /// large it is set, because layout placed each one's rectangle exactly its own
        /// <see cref="Font.Ascent"/> above the line's baseline - so the first is taken and the rest
        /// cannot disagree.
        /// </para>
        /// </remarks>
        internal double? AlphabeticBaselineOn(CssLineBox? line, CssBox decoratingBox)
        {
            if (line is null || _words.Count == 0) return null;

            foreach (var word in line.Words)
            {
                if (!_words.TryGetValue(word, out var placed)) continue;
                if (IsShiftedOffTheBaseline(placed.Owner, decoratingBox)) continue;

                // The word's own style font, not the face DrawWordGlyphs may fall back to per codepoint:
                // a fallback face is re-seated on this same baseline (see AddInkExclusions, which shifts a
                // word's draw origin by exactly the difference between the two ascents), so it is the
                // style font's ascent that layout measured the rectangle's top from.
                var wordStyle = word.FirstLineStyle ?? placed.Owner;
                return placed.Rect.Y + wordStyle.ActualFont.Ascent;
            }

            return null;
        }

        /// <summary>
        /// Whether <c>vertical-align</c> moves <paramref name="owner"/>'s words off the baseline their
        /// line shares, looking only at the boxes strictly below <paramref name="decoratingBox"/> - see
        /// <see cref="AlphabeticBaselineOn"/> for why the decorating box's own value is not one of them.
        /// </summary>
        private static bool IsShiftedOffTheBaseline(CssBox owner, CssBox decoratingBox)
        {
            for (var box = owner; box is not null && !ReferenceEquals(box, decoratingBox); box = box.ParentBox)
            {
                var verticalAlign = box.VerticalAlign.Value;

                // A length (or calc) is a shift by definition; among the keywords only `baseline` leaves
                // the word where the line's own baseline runs.
                if (verticalAlign.IsValue || verticalAlign.Keyword != VerticalAlignment.Baseline) return true;
            }

            return false;
        }

        /// <summary>
        /// Accumulates one fragment subtree.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <b>An atomic inline ends the walk down that branch and contributes no span</b>, only an
        /// exclusion: css-text-decor-3 §2.4 does not decorate it, and its contents live in an independent
        /// formatting context, so a nested image inside an <c>inline-block</c> is already covered by
        /// excluding the <c>inline-block</c> itself. Its own text is not ink the line has to skip either,
        /// for the same reason — the line never reaches it.
        /// </para>
        /// <para>
        /// <b>A line-hosted box contributes its rectangles but the walk continues past it</b>, with
        /// <paramref name="contributesSpan"/> cleared. Its rectangle already covers its content, including
        /// its own padding and border, which §2.4 requires be decorated (unlike the decorating box's own),
        /// so no descendant may widen the span a second time — but an atomic inline nested inside it, as in
        /// <c>&lt;span&gt;xx &lt;img&gt; yy&lt;/span&gt;</c>, is still one the line has to break around,
        /// and ending the walk here is what used to hide it. Anything not line-hosted is a block-level box
        /// whose own rectangle is its border box again, and is descended into still contributing.
        /// </para>
        /// <para>
        /// <b>Out-of-flow descendants are skipped outright</b>, per the same section.
        /// </para>
        /// </remarks>
        private void Collect(BoxFragment fragment, bool contributesSpan)
        {
            if (fragment.Box.IsOutOfFlow) return;

            // The Quirks Mode Standard 3.11: in quirks mode a decoration does not propagate into a table element. (Collect is only asked of
            // descendants of the decorating box, so a table that decorates itself is not left out.)
            if (fragment.Box is { HtmlTag.Name: "table" } table && table.HtmlContainer?.DocumentMode == DocumentMode.Quirks) return;

            // A replaced element that is not inline - an <svg> or <img> blockified as a flex or grid item - is no atomic inline, but it
            // has no inline content for the decoration to land on either, and its own rectangle is not a line of text (§2.4).
            // An inline one is atomic, and is left out of the line like any other atomic inline.
            if (DomUtils.IsAtomicInline(fragment.Box))
            {
                // text-decoration-skip: none draws the line through an atomic inline too.
                if ((_skip & DecorationSkips.Objects) != 0) RecordExclusions(fragment);
                return;
            }

            if (MonolithicContent.IsReplaced(fragment.Box)) return;

            var hosted = false;

            foreach (var lineFragment in fragment.Lines)
            {
                if (lineFragment.Line is not { } lineBox) continue;

                hosted = true;

                if ((_skip & DecorationSkips.BoxDecoration) != 0) RecordBoxDecoration(fragment.Box, lineFragment.Rect, lineBox);

                if (!contributesSpan) continue;

                if (_spans.TryGetValue(lineBox, out var existing))
                {
                    _spans[lineBox] = Rect.Union(existing, lineFragment.Rect);
                }
                else
                {
                    _spans.Add(lineBox, lineFragment.Rect);
                    _order.Add(lineBox);
                }
            }

            CollectWords(fragment);

            foreach (var child in fragment.Children)
            {
                Collect(child, contributesSpan && !hosted);
            }
        }

        /// <summary>
        /// <c>text-decoration-skip: box-decoration</c>: an inline box's margin, border and padding at the ends where it opens and closes are
        /// ranges the decorating box's line does not cross. A line holding both ends of the box skips both.
        /// </summary>
        private void RecordBoxDecoration(CssBox box, Rect rect, CssLineBox line)
        {
            if (box.IsBlock || box.DerivedStyle.ActualDisplay != Keywords.Inline) return;

            if (box.FirstHostingLineBox is null || box.FirstHostingLineBox.Equals(line))
            {
                var start = box.ActualMarginLeft + box.ActualBorderLeftWidth + box.ActualPaddingLeft;
                if (start > 0) AddExclusion(line, new DecorationInterval(rect.Left - box.ActualMarginLeft, rect.Left + box.ActualBorderLeftWidth + box.ActualPaddingLeft));
            }

            if (box.LastHostingLineBox is null || box.LastHostingLineBox.Equals(line))
            {
                var end = box.ActualMarginRight + box.ActualBorderRightWidth + box.ActualPaddingRight;
                if (end > 0) AddExclusion(line, new DecorationInterval(rect.Right - box.ActualBorderRightWidth - box.ActualPaddingRight, rect.Right + box.ActualMarginRight));
            }
        }

        private void CollectWords(BoxFragment fragment)
        {
            foreach (var wordFragment in fragment.Words)
            {
                var word = wordFragment.Word;

                // Only real glyph runs carry ink to skip. A line break has no geometry, and an image or
                // a leader is not text the ink scanner can shape - a leader in particular is a tiled
                // pattern whose painted extent is not its word's own string.
                if (word.IsLineBreak || word.IsImage || word is CssRectLeader) continue;

                _words[word] = new DecorationWord(wordFragment.Rect, word, fragment.Box);
            }
        }

        /// <summary>
        /// Records <paramref name="fragment"/>'s margin box, per line box it sits on, as a range no
        /// decoration line may cross. Every rectangle layout records is a border box, so the margins are
        /// added back here — §2.4 says only that an atomic inline is not decorated, not which of its boxes
        /// bounds the gap, so taking the margin box is this engine's own choice.
        /// </summary>
        private void RecordExclusions(BoxFragment fragment)
        {
            var box = fragment.Box;

            foreach (var lineFragment in fragment.Lines)
            {
                if (lineFragment.Line is not { } lineBox) continue;

                var rect = lineFragment.Rect;
                var interval = new DecorationInterval(
                    rect.Left - box.ActualMarginLeft, rect.Right + box.ActualMarginRight);

                if (_exclusions.TryGetValue(lineBox, out var list))
                {
                    list.Add(interval);
                }
                else
                {
                    _exclusions.Add(lineBox, [interval]);
                }
            }
        }
    }
}
