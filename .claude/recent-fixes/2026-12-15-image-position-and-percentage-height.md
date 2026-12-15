# Image origin no longer floored (#2562); percentage height on non-inline images (#2563)

**#2562.** `ReplacedFragmentPainter.ContentRect` floored the content origin to whole points whenever box snapping was off,
so every replaced element drew up to 1pt up-left of its border box. The floor is gone, through a virtual
`FloorsContentOrigin` that only `MathFragmentPainter` overrides: `FormulaFragments.Build` places a formula's element
fragments against the same floored origin, so removing it for math alone would split a formula from its own parts. The
same floor was copied into three geometry readers that must agree with the painter: `CssBoxImage.GetLinkSource`,
`CssBoxSvg.GetLinkSource` (link annotations over an SVG image) and `CursorQueries.ContentRectOf` (an iframe's hit
rectangle); all three now read the exact rectangle. (They never applied the pixel snapping the painter does when
`SnapBoxDecorationsToCssPixels` is on; that pre-existing mismatch is unchanged.)

**#2563.** `MeasureIntrinsicSize` resolved a percentage height against `word.OwnerBox.ContainingBlock`. A probe of the box
tree showed why only inline images worked: a `display: block` image becomes an inline image inside an anonymous block, a
floated one sits in an anonymous block, and an absolutely positioned one in two nested anonymous blocks, all with
`height: auto`, so the percentage was never definite. CSS 2.1 §9.2.1.1 says anonymous block boxes are ignored when
resolving percentages; `ReplacedPercentageHeightBasis` walks past them (anonymous *block* boxes only: the review pass caught a
first version that also skipped an anonymous table cell, sizing `<div style="display:table;height:200pt"><img
style="height:50%">` from the table's provisional height, 7.5pt instead of its natural 3pt), and uses the nearest positioned ancestor for an
absolutely positioned image (§10.1). Scoped to replaced elements on purpose: making every percentage skip anonymous
blocks touches all block layout and was not measured.

**Evidence:** three origin tests and seven percentage tests (sizes, plus where an absolute and a block image are drawn)
fail on the old code; 3,522 image/SVG/MathML/replaced/Acid2 tests pass.
