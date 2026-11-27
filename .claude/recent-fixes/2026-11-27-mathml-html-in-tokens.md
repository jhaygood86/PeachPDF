# HTML inside MathML tokens, HTML annotations, and what MathML Core says they are

**What landed.** A MathML token (`mi mo mn ms mtext`) that holds HTML elements lays that HTML out with the box engine and the formula sets it as one box. An `annotation-xml` with an HTML encoding is an HTML integration point. A formula is atomic to the box passes that decide block-in-inline, first-letter and first-line.

**The load-bearing idea.** `CssBoxMath.EnsureLayout` is synchronous and the box layout is not, so `MathHtmlTokens.LayOutAsync` runs from `MeasureWordsSize` (made async) before it: each HTML-bearing token gets an anonymous holder block (its children are moved into it and put back), laid out through `RunningElementLayout` and frozen with `MarginBoxContentFragmentBuilder`. The result (`CssBox.MathHtml`: width, height, first baseline, fragment) is read by the builder through `IMathSourceNode.HtmlContentSize`, and `MathLayoutEngine.LayoutToken` returns one `MathBox` of that size. `MathElementFragmentPainter` paints the frozen fragment translated to the content corner, under a clip in the content's own space.

**Found by running it, not by reading it.**
- The fragment has to be built *before* the children go back to the token: the holder is what holds them, and a fragment built after is empty. A token with a plain child painted, a wrapped one did not, because
- `MarginBoxContentFragmentBuilder` gave an inline box with no rectangle one empty line at the origin, which the painter's culling reads as outside every clip and so hides the subtree. An inline box with nothing of its own now has no line and is entered for its children.
- The painter culls against the canvas clip, and the content sits at the origin of its own space: without a clip pushed in that space (as `SvgForeignObjectContent` does) nothing is drawn.
- `GetMinMaxWidth` left generated content (the quotes of `q`) out of the width and the line wrapped. The width is now how far a layout with room to spare reaches, and the layout is run again that wide.
- Children of a token are blockified (Chrome computes `display: block` for the span in an `mtext`); `::first-line` on such a span only works because of it. They go through `NormalizeFlexOrGridItem`.
- A formula's descendants must not take the first-line style of the block around it, nor be the first letter of it (`FindFirstLetterTargetTextBox`, `ResolveFirstLineInlineStyle`): the text of a token with a `<br>` became real boxes and was painted red by `div::first-line`.
- `ContainsInlinesOnlyDeep` did not treat `CssBoxMath` as opaque, so an HTML block in an annotation split the paragraph around the formula in two.
- `AdoptScriptedSource` re-parsed the markup a script left of an XML document as XML. It now switches to HTML, as `SetHtml` does.

**Not done, deliberately.** Hit testing, selection and links inside the HTML of a token; operator spacing for an `mo` that holds HTML (`mo-single-char-and-children`); an `mo` that holds HTML is sized as HTML and does not stretch. Mixed text and element content is not given the anonymous boxes the other box passes make.

**Evidence.** MathML reftests 142, scripting 262 (up from 140 and 259); every module checked against its floors, plain and scripting, and the DOM testharness tier: no regressions. New tests in `FormulaHtmlContentTests`, `FormulaAnnotationParsingTests`.
