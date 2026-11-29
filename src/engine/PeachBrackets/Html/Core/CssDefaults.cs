// "Therefore those skilled at the unorthodox
// are infinite as heaven and earth,
// inexhaustible as the great rivers.
// When they come to an end,
// they begin again,
// like the days and months;
// they die and are reborn,
// like the four seasons."
// 
// - Sun Tsu,
// "The Art of War"

using PeachBrackets.Css;
using PeachBrackets.Html.Utils;
using System.Collections.Frozen;
using System.Collections.Generic;

namespace PeachBrackets.Html
{
    internal static class CssDefaults
    {
        /// <summary>
        /// CSS Specification's Default Style Sheet for HTML 4
        /// </summary>
        /// <remarks>
        /// http://www.w3.org/TR/CSS21/sample.html
        /// </remarks>
        public const string DefaultStyleSheet = """
                                                
            html, address,
            article, aside,
            footer, header,
            blockquote,
            body, dd, div,
            dl, dt, fieldset, form,
            frame, frameset,
            figure, figcaption,
            h1, h2, h3, h4,
            h5, h6, 
            hgroup, main, nav,
            section, search,
            ol, p, ul, center,
            dir, menu, pre,
            details, summary, legend,
            hr               { display: block }
            /* HTML Standard 15.5.4: the first summary child of a details is a list item with a disclosure marker. */
            details > summary:first-of-type
                            { display: list-item; list-style: disclosure-closed inside }
            details[open] > summary:first-of-type
                            { list-style-type: disclosure-open }
            legend           { padding-inline: 2px }
            foreignObject    { display: block }
            li              { display: list-item }
            /* HTML Standard 15.3.1 "Hidden elements", verbatim except where noted. */
            area, base, basefont, datalist, head, link, meta, noembed,
            noframes, param, rp, script, source, style, template, title, track
                            { display: none }
            [hidden]:not([hidden=until-found i]):not(embed)
                            { display: none }
            /* The spec also gives [hidden=until-found i]:not(embed) content-visibility: hidden, which
               PeachPDF has no property for: until-found content stays visible, which is what a static
               page wants. */
            embed           { display: inline-block }
            embed[hidden]   { display: inline; height: 0; width: 0 }
            input[type=hidden i]
                            { display: none !important }
            /* `scripting` reports none for a PDF, so this block never matches and <noscript> content
               renders; it is here so the sheet stays the spec's own. */
            @media (scripting) {
              noscript      { display: none !important }
            }
            table           { display: table }
            tr              { display: table-row }
            thead           { display: table-header-group }
            tbody           { display: table-row-group }
            tfoot           { display: table-footer-group }
            col             { display: table-column }
            colgroup        { display: table-column-group }
            td, th          { display: table-cell }
            td, th          { padding: 1px }
            caption         { display: table-caption }
            th              { font-weight: bolder }
            caption         { text-align: center }
            body            { margin: 8px }
            /* HTML Standard 15.3.3, 15.3.6 and 15.3.7: the block margins of headings, paragraphs and
               lists. `fieldset` and `form` have none (a quirks-mode `form` gets a bottom margin, in the
               quirks block at the end of the sheet). The inline margins are the physical
               spelling of the standard's logical ones, for the reason given at the `hr` rule. */
            h1              { font-size: 2em; margin: .67em 0 }
            h2              { font-size: 1.5em; margin: .83em 0 }
            h3              { font-size: 1.17em; margin: 1em 0 }
            h4              { font-size: 1em; margin: 1.33em 0 }
            h5              { font-size: .83em; margin: 1.67em 0 }
            h6              { font-size: .67em; margin: 2.33em 0 }
            p, blockquote,
            figure, ul, ol,
            dl, dir, menu   { margin: 1em 0 }
            figure          { margin-left: 40px; margin-right: 40px }
            h1, h2, h3, h4,
            h5, h6, b,
            strong          { font-weight: bolder; }
            blockquote      { margin-left: 40px; margin-right: 40px }
            i, cite, em,
            var, address    { font-style: italic }
            pre, tt, code,
            kbd, samp       { font-family: monospace }
            math            { font-family: math; math-style: compact; direction: ltr; text-indent: 0; letter-spacing: normal; line-height: normal; word-spacing: normal; font-style: normal; font-weight: normal }
            math[display="block" i] { math-style: normal; display: block; text-align: center }
            math[display="inline" i] { math-style: compact }
            mphantom        { visibility: hidden }
            math semantics > :not(:first-child), math maction > :not(:first-child) { display: none }
            slot:-peachpdf-shadow-slot { display: contents }
            mi              { text-transform: math-auto }
            mtd             { padding: 0.5ex 0.4em; text-align: center }
            merror          { border: 1px solid red; background-color: lightyellow }
            math            { font-family: math }
            mfrac           { padding-inline-start: 1px; padding-inline-end: 1px }
            math[displaystyle="true" i]  { math-style: normal }
            math[displaystyle="false" i] { math-style: compact }
            /* MathML Core 3.1.3: a formula is laid out in the horizontal-tb writing mode whatever its elements ask for, and its elements do not float. */
            math, math *    { writing-mode: horizontal-tb !important }
            math *          { float: none }
            pre             { white-space: pre }
            button, textarea,
            input, select   { display: inline-block; line-height: normal }
            big             { font-size: 1.17em }
            small, sub, sup { font-size: .83em }
            sub             { vertical-align: sub }
            sup             { vertical-align: super }
            /* HTML Standard 4.9.1 "Tables": a real table element's own `width`/`height` are border-box,
               so a document written against today's (padding-ignored) behavior keeps it. A `display:
               table` element with no author box-sizing stays content-box, the CSS Sizing 3 default -
               this rule matches only the element, never the computed display value. */
            table           { border-spacing: 2px; box-sizing: border-box; }
            thead, tbody,
            tfoot, tr       { vertical-align: middle }
            td, th          { vertical-align: inherit }
            s, strike, del  { text-decoration: line-through }
            /* HTML Standard 15.3.11, verbatim: border-color is left at its initial currentColor in
               both rules, and every colour a rule paints is derived from `color: gray` below.

               An engraved rule's two greys are NOT declared anywhere.
               DerivedStyle.ResolveBorderSideColor resolves a beveled border side's currentColor
               against a fixed light base rather than the box's colour, exactly as Blink does, so
               `border-style: inset` here shades that base into #9a9a9a over #eeeeee on its own -
               which is why `color: gray` does not tint a default rule, and why neither does an
               inherited colour from an ancestor.

               A rule carrying either presentational attribute is flat rather than engraved, so
               nothing is derived and currentColor resolves to `color` itself: gray for a bare
               <hr noshade>, and red for <hr color=red>, since the colour attribute is a
               presentational hint for the color property (DomParser.TranslateAttributes).
               Specificity (0,1,1) beats the bare hr rule whatever their order.

               Both rules previously had to declare the colour the engine could not yet derive -
               first as four per-side greys, which were Chrome's already-shaded OUTPUT baked in
               (harmless while <hr> ignored border-style, a double darkening the moment it stopped,
               issue #1225), then as the single #eee base they derive from (issue #1226). Keep
               deriving: a colour written here is one the cascade stops being able to reason about,
               which is what made `hr { border-style: dashed }` paint #eee instead of gray.

               margin is the HTML Standard's own rule for the element (`margin-block: 0.5em;
               margin-inline: auto`), and the only place a default margin belongs: a declaration here
               is one an author overrides in the ordinary way, which a substitution applied inside
               margin collapsing after the cascade had decided could never be (`hr { margin: 0 }` was
               silently discarded). The `auto` inline margins are what centre a rule narrower than
               its container.

               Written with the PHYSICAL margin shorthand, not the spec's logical spelling, on purpose:
               a logical declaration always beats a physical one on the same edge whatever their
               origin or order (see the logical-properties limitation in html-css-support.md), so a
               UA `margin-block` would defeat every author `margin` and every `align` hint. Nothing
               here is writing-mode dependent, since a rule is not laid out vertically.

               background-color: currentcolor fills a flat rule's content box in its own colour, as
               Blink does: without it a thick <hr size=10 color=red> is two red lines with a white
               gap between them. A bare rule has no content height, so it changes nothing there. */
            hr              { color: gray; border-style: inset; border-width: 1px; margin: 0.5em auto; }
            canvas          { display: inline-block; width: 300px; height: 150px }
            canvas[content=drawable] > *           { position: static !important }
            canvas[content=drawable] [drawable]    { isolation: isolate !important }
            iframe          { border: 2px solid #A0A0A0; border-right-color: #E3E3E3; border-bottom-color: #E3E3E3; }
            hr[color],
            hr[noshade]     { border-style: solid; background-color: currentcolor; }
            ol, ul, dir,
            menu, dd        { margin-left: 40px }
            ol              { list-style-type: decimal }
            ol, ul, dir,
            menu            { counter-reset: list-item }
            li::marker      { margin-right: 5px }
            /* css-gcpm-3 Appendix B's own default footnote stylesheet. The @page block is what makes
               the footnote counter an ordinary cascaded counter: an author counter-reset on an
               applicable @page replaces this declaration wholesale, which is how counter-reset: none
               (or any set omitting `footnote`) produces continuous numbering across pages. float and
               column-span are declared here to match the spec exactly, and neither has any effect:
               PeachPDF's note area is always page-bottom and full-width. column-span parses and is
               simply never read; `float: bottom` is a css-page-floats page-float value PeachPDF does
               not implement at all, so it is dropped as an invalid value - deliberately, since adding
               it to the float keyword set purely to satisfy this rule would make
               `@supports (float: bottom)` claim support that does not exist. */
            @page           { counter-reset: footnote;
                              @footnote { counter-increment: footnote; float: bottom;
                                          column-span: all; height: auto } }
            /* The marker's trailing ". " is folded into its own content rather than written as the
               spec's separate ::footnote-marker::after rule - PeachPDF cannot match a pseudo-element
               on a pseudo-element, and the rendered result is identical. */
            *::footnote-marker
                            { content: counters(footnote, ".") ". ";
                              list-style-position: inside }
            *::footnote-call
                            { content: counter(footnote); vertical-align: super; font-size: 65% }
            @supports (font-variant-position: super) {
              *::footnote-call
                            { content: counter(footnote); vertical-align: baseline; font-size: 100%;
                              line-height: inherit; font-variant-position: super }
            }
            :is(dir, dl, menu, ol, ul) :is(dir, dl, menu, ol, ul)
                            { margin-top: 0; margin-bottom: 0 }
            ol ul, ul ul    { list-style-type: circle }
            ul ul ul, 
            ol ul ul, 
            ul ol ul        { list-style-type: square }
            u, ins          { text-decoration: underline }
            
            br:before       { content: "\A" }
            q:before        { content: open-quote }
            q:after         { content: close-quote }
            :before, :after { white-space: pre-line }
            center          { text-align: center }
            :link, :visited { text-decoration: underline }
            :focus          { outline: thin dotted invert }
            
            /* Begin bidirectionality settings (do not change) */
            BDO[DIR="ltr"]  { direction: ltr; unicode-bidi: isolate-override }
            BDO[DIR="rtl"]  { direction: rtl; unicode-bidi: isolate-override }

            *[DIR="ltr"]    { direction: ltr; unicode-bidi: isolate }
            *[DIR="rtl"]    { direction: rtl; unicode-bidi: isolate }

            /* MathML Core 2.1.4: dir on a MathML element is a presentational hint for direction. The attribute of a foreign element is matched
               case-sensitively, so the rules above, which are spelt for HTML, do not reach it. */
            math[dir="ltr" i], math *[dir="ltr" i] { direction: ltr }
            math[dir="rtl" i], math *[dir="rtl" i] { direction: rtl }

            /* Redundant with the *[DIR=...] rule above now that both resolve to isolate - kept
               explicit (and at matching attribute-selector specificity, 0,1,1) so <bdi> keeps
               isolate on its own terms per the HTML Standard, independent of whatever value a
               future edit gives the general rule for other dir-bearing elements. */
            bdi[DIR="ltr"], bdi[DIR="rtl"] { unicode-bidi: isolate }

            /* Spelt with css-break-3's break-* properties rather than the legacy page-break-*
               aliases. The two share their storage and their initial value (see InitialValues
               below), so this is the same cascade either way - but the sheet is where a reader
               learns the house spelling, and thead/tfoot's rule below has no legacy alias at all. */
            @media print {
              h1, h2, h3,
              h4, h5, h6    { break-after: avoid }

              /* css-tables-3 6.2 repeats a header or footer group across the pages a table spans
                 only where the group carries an avoid break-inside. Every print engine repeats one
                 unconditionally, so the condition belongs here as the default rather than in the
                 layout engine as an exception: an author who wants the group laid out once, in
                 flow, writes break-inside: auto on it. */
              thead, tfoot  { break-inside: avoid }
            }

            /* Not in the specification but necessary */
            a:any-link      { color: #0055BB; text-decoration:underline }
            table           { border-color:#dfdfdf; }
            td, th          { border-color:#dfdfdf; }
            pre             { font-size: 10pt; margin: 1em 0 }

            /* Default -peachpdf-pdf-tag-type mapping (used only when tagged PDF output is
               enabled; harmless no-op otherwise). Author stylesheets may override any of
               these, or set -peachpdf-pdf-tag-type: none to suppress tagging entirely. */
            h1              { -peachpdf-pdf-tag-type: H1 }
            h2              { -peachpdf-pdf-tag-type: H2 }
            h3              { -peachpdf-pdf-tag-type: H3 }
            h4              { -peachpdf-pdf-tag-type: H4 }
            h5              { -peachpdf-pdf-tag-type: H5 }
            h6              { -peachpdf-pdf-tag-type: H6 }
            p               { -peachpdf-pdf-tag-type: P }
            html, body      { -peachpdf-pdf-tag-type: none }
            div, header,
            footer, main,
            address, hgroup,
            fieldset, form,
            center, dir,
            menu, pre       { -peachpdf-pdf-tag-type: Div }
            span            { -peachpdf-pdf-tag-type: Span }
            ul, ol          { -peachpdf-pdf-tag-type: L }
            li              { -peachpdf-pdf-tag-type: LI }
            li::marker      { -peachpdf-pdf-tag-type: Lbl }
            dl              { -peachpdf-pdf-tag-type: DL }
            dt              { -peachpdf-pdf-tag-type: DT }
            dd              { -peachpdf-pdf-tag-type: DD }
            table           { -peachpdf-pdf-tag-type: Table }
            tr              { -peachpdf-pdf-tag-type: TR }
            th              { -peachpdf-pdf-tag-type: TH }
            td              { -peachpdf-pdf-tag-type: TD }
            thead           { -peachpdf-pdf-tag-type: THead }
            tbody           { -peachpdf-pdf-tag-type: TBody }
            tfoot           { -peachpdf-pdf-tag-type: TFoot }
            caption,
            figcaption      { -peachpdf-pdf-tag-type: Caption }
            img, svg,
            figure          { -peachpdf-pdf-tag-type: Figure }
            blockquote      { -peachpdf-pdf-tag-type: BlockQuote }
            q               { -peachpdf-pdf-tag-type: Quote }
            article         { -peachpdf-pdf-tag-type: Art }
            section, nav,
            aside           { -peachpdf-pdf-tag-type: Sect }
            hr              { -peachpdf-pdf-tag-type: Artifact }
            math            { -peachpdf-pdf-tag-type: Formula }
            code, kbd,
            samp, var       { -peachpdf-pdf-tag-type: Code }
            a[href]         { -peachpdf-pdf-tag-type: Link }

            /* Default bookmark-level mapping (css-content-3 §2) - author stylesheets may override
               any of these, or set bookmark-level: none to exclude a heading from the generated PDF
               outline. Every other element defaults to bookmark-level: none (this property's own
               initial value), which is also PeachPDF's zero-config "no bookmarks" state for a
               document with no headings - see BookmarkOutlineBuilder. */
            h1              { bookmark-level: 1 }
            h2              { bookmark-level: 2 }
            h3              { bookmark-level: 3 }
            h4              { bookmark-level: 4 }
            h5              { bookmark-level: 5 }
            h6              { bookmark-level: 6 }

            /* Default form-field chrome. CSS 2.1's own sample sheet leaves input/select with no
               border or background at all - a form control's baseline look is UA "widget"
               rendering, not something CSS defines - so PeachPDF supplies a plain rectangle here
               matching the classic browser text-field look, the same border/background/padding
               every -peachpdf-pdf-form-field-eligible box (text/checkbox/radio/select) rendered
               unconditionally before real CSS-driven form-field styling existed. Applies whether
               or not EnableInteractivePdfForms is on - a form field is an ordinary static box
               otherwise. A checkbox/radio's own circular shape and check-mark/dot glyph are drawn
               in code (FormFieldChrome), not CSS, so no radius/glyph rule belongs here. Author
               stylesheets may override any of this like any other UA default.

               A checkbox/radio is a square widget, not a text field, so it takes none of that
               text-field padding - every browser's own UA sheet zeroes it there for the same reason
               (Chrome/Firefox: `padding: initial`), and with 1pt 2pt applied a 13x13px control comes
               out visibly wider than it is tall, which for a radio button means a visibly elliptical
               ring. The margin is in the same few-pixels-around-the-widget range every browser's UA
               sheet uses (they do not agree on the exact value, and no spec states one), so a bare
               `<input type=checkbox> Label` gets browser-like breathing room rather than sitting
               flush against the label text. */
            input, select   { border: 0.75pt solid black; background-color: white; padding: 1pt 2pt; }
            textarea        { border: 0.75pt solid black; background-color: white; padding: 1pt 2pt; font-family: monospace; }
            input::placeholder,
            textarea::placeholder { color: #7f7f7f; }
            input[type=checkbox],
            input[type=radio] { padding: 0; margin: 3px 3px 3px 4px; }

            /* A progress bar and a meter are drawn by the renderer (MeterFragmentPainter) at the size the HTML standard's rendering section gives
               them: ten ems wide and one tall, sitting a little below the baseline. Their content is fallback text for a UA that cannot draw them,
               so it is not painted. */
            progress, meter { display: inline-block; width: 10em; height: 1em; vertical-align: -0.2em; box-sizing: border-box; }

            /* A details element that is not open shows only its first summary. The rest of it is hidden by the content box DomParser puts around it
               (WrapDetailsContents), not by a rule here: the HTML Standard hides it with content-visibility: hidden, which an author's display cannot undo, and a
               rule on the children would lose to an author rule such as .panel { display: flex }. */

            /* The rules the HTML Standard expects "in quirks mode" (rendering 15.3.3, 15.3.7, 15.3.8, 15.3.9, 15.3.10 and 15.4.2), which apply only
               to a document in quirks mode: -peachpdf-quirks-mode is true for it alone (DocumentMode.Quirks), so the other modes never see them. It
               comes last so that it wins a tie of specificity with the rules above; being in the user-agent origin, it loses to any author rule.

               Margins are written with the physical properties for the reason given at the `hr` rule: a logical declaration here would defeat
               an author's physical margin. That makes 15.3.9 right for a horizontal writing mode only, and the standard's "block start" for
               a vertical one is not reached.

               15.3.9: an element with default margins that is the first thing in a body or cell loses its top margin, and its bottom one when it
               also holds nothing, and so on. "Substantial" counts text, which :first-child does not, hence the three -peachpdf pseudo-classes.
               The listed elements are the standard's "elements with default margins". */
            @media (-peachpdf-quirks-mode) {
              form          { margin-bottom: 1em }

              li            { list-style-position: inside }
              li :is(dir, menu, ol, ul)
                            { list-style-position: outside }
              :is(dir, menu, ol, ul) :is(dir, menu, ol, ul, li)
                            { list-style-position: unset }

              table         { font-weight: initial; font-style: initial; font-variant: initial; font-size: initial;
                              line-height: initial; white-space: initial; text-align: initial }

              input:not([type=image i]), textarea
                            { box-sizing: border-box }

              img[align=left i]  { margin-right: 3px }
              img[align=right i] { margin-left: 3px }

              :is(body, td, th) > :is(blockquote, dir, dl, h1, h2, h3, h4, h5, h6, listing, menu, ol, p, plaintext, pre, ul, xmp):-peachpdf-no-substantial-previous
                            { margin-top: 0 }
              :is(body, td, th) > :is(blockquote, dir, dl, h1, h2, h3, h4, h5, h6, listing, menu, ol, p, plaintext, pre, ul, xmp):-peachpdf-no-substantial-previous:-peachpdf-blank
                            { margin-bottom: 0 }
              :is(td, th) > :is(blockquote, dir, dl, h1, h2, h3, h4, h5, h6, listing, menu, ol, p, plaintext, pre, ul, xmp):-peachpdf-no-substantial-following:-peachpdf-blank
                            { margin-top: 0 }
              :is(td, th) > p:-peachpdf-no-substantial-following
                            { margin-bottom: 0 }
            }
        """;

        /// <summary>
        /// CSS properties that are inherited from a parent element (per CSS spec and PeachPDF's InheritStyle implementation).
        /// Forwards to the generated <see cref="CssPropertyRegistry"/> — the single, JSON-authored source of
        /// every property's inheritance/initial-value/dispatch metadata (see CLAUDE.md's generator section).
        /// </summary>
        /// <remarks>
        /// <c>box-sizing</c> is deliberately absent: <a href="https://www.w3.org/TR/css-sizing-3/#box-sizing">CSS
        /// Box Sizing 3 §3</a> defines it as <c>inherited: no</c>. It used to be listed here (and copied in
        /// <c>InheritStyle</c>'s "always" section) as a PeachPDF-specific deviation; fixed as part of splitting
        /// <c>ComputedStyle</c> into per-area records, since <c>box-sizing</c> had to land in exactly one area
        /// either way and the non-inherited box-model area was the spec-correct home for it.
        /// <c>vertical-align</c> is deliberately absent too: <a href="https://www.w3.org/TR/CSS21/visudet.html#propdef-vertical-align">CSS
        /// 2.1 §10.8.1</a> defines it as <c>Inherited: no</c>. It used to be listed here (and copied
        /// unconditionally in <c>InheritStyle</c>'s "always" section) as a PeachPDF-specific deviation; fixing it
        /// required first auditing <c>CssLayoutEngine.ApplyVerticalAlignment</c>'s <c>::first-line</c> heuristic,
        /// which (before the fix) relied on that unconditional inheritance to seed its shadow box - see
        /// <c>Parse.DomParser.ResolveFirstLineStyle</c>'s explicit re-seed.
        /// </remarks>
        public static FrozenSet<string> InheritedProperties => CssPropertyRegistry.InheritedProperties;

        /// <summary>
        /// Returns the CSS spec initial value for the given property name, or null if unknown. Forwards to
        /// <see cref="CssPropertyRegistry.GetInitialValue"/> — the single source used both to seed every box's
        /// defaults at the start of the cascade (<see cref="Parse.DomParser.CascadeApplyStyles"/>, per CSS
        /// Cascade &amp; Inheritance 4 §2.1 "Defaulting") and to resolve the <c>initial</c>/<c>unset</c>/
        /// <c>revert</c> keywords — so the two can never disagree, and there is no second copy to drift.
        /// </summary>
        public static string? GetInitialValue(string propertyName) =>
            CssPropertyRegistry.GetInitialValue(propertyName);

        /// <summary>The single initial-value store, exposed read-only so the cascade can seed every box from it.</summary>
        public static IReadOnlyDictionary<string, string?> InitialValues => CssPropertyRegistry.InitialValues;
    }
}
