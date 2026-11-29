# Block elements of a formula, and what painting a detached tree needs

`mathml/relations/css-styling/floats/floating-inside-mathml-with-block-display` (Chrome passes; Firefox and Safari do not). It took four steps, each found by looking at the render:

1. The element is an island (`MathHtmlTokens.IsIsland`: display `block`, `inline-block`, `flex`, `grid`, `flow-root`, position static) and `ResetFloatsInFormulas` leaves the floats
   inside one alone. Use the *specified* `Display.Value` and `Position`: the computed display of an absolutely positioned `mspace` is `block`, which made `clip.html` and `transform.html` islands.
2. `MarginBoxContentFragmentBuilder` dropped every out-of-flow child. Main has the same fix (the running-element one, b0c78f1a7); this branch is older, so the same change is made here.
3. The island must be painted with `PaintDetached`: floats are found by `StackingOrder.Flatten`, which searches only from a local ordering scope or a detached root.
4. `Flatten` also stopped on `HtmlContainerInt.HasStackingHoistCandidates`, which is read off the document's tree - and a formula's content is not in it (the box empties itself when
   laid out). A detached root now searches its own tree whatever the flag says.
The clip of the island is the content's extent (`MathHtmlContent.ExtentHeight`, the lowest edge of any box under it), not the height of its flow, or the float is cut at the line.
Evidence: MathML scripting reftests 273.
