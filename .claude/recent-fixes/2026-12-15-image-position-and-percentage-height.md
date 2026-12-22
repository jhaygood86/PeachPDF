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

**A cyclic case found by WPT.** Looking through the anonymous block lost `css-flexbox/percentage-heights-024.html`: an inline
`<canvas style="height:100%">` beside a block, in an item of a column flex container whose height is auto. The engine
records a column item's flexed height as definite even there (`AlgorithmicDefiniteHeight`, issue #1167), so the canvas
resolved against a height its own content produced. The flex engine now also records `HeightFromContentInIndefiniteFlex`
(set in the indefinite-container branch when the item has no length `flex-basis` or `height`), and the replaced-element
walk stops at the anonymous block when it would land on such an item. Only that walk reads the flag: every other
percentage keeps resolving against the flexed height, as #1167 wants, and `percentage-heights-020` (the item has its own
`height`) still resolves. Two test cases, the auto one failing before.

## After the maintainer's review

**Images that vanished.** `MeasureIntrinsicSize` resolved the percentage against `ResolveDefiniteHeightValue(basis) ?? basis.Size.Height`
whenever `IsHeightDefinite(basis)` was true. A basis that is definite but has no height yet when the image is measured (an
`aspect-ratio` box, an absolutely positioned wrapper, a cell stretched to its table's `height`) gave 0, so the image was not drawn.
It now resolves only when one of the two gives a height, and otherwise keeps its natural size, as an indefinite basis leaves it.

**An absolute image resolved against the wrong box.** An absolutely positioned image is static inside an anonymous block that carries
its position. The walk through anonymous blocks went straight through that wrapper and landed on whatever held it (a flex or grid
item), so the image took that item's height instead of its nearest positioned ancestor's. The wrapper now stands for the image:
`ReplacedPercentageHeightBasis` stops at it and resolves against `PercentageBase(wrapper)`. The trap here: returning `ContainingBlock`
for an absolute box looks equivalent but is not, since the image itself is static and never takes that branch.

**A column flex item growing into a `min-height`.** That path (`growIntoMinHeight`) goes through `ResolveFlexibleLengths`, which records
`AlgorithmicDefiniteHeight`, but the container's own height is still auto, so the item's flexed height is not definite (css-flexbox-1
§9.8). `HeightFromContentInIndefiniteFlex` is now set there too, before the lengths are resolved (they lay each item out again), for any
item without a length `height`: a `flex: 1` item has a `flex-basis` of 0, so "sized by its content" was the wrong test for it.

**Content box.** The height found is the basis's border box; the percentage now refers to its content box, or its padding box for an
absolutely positioned image (§10.1). On main an inline image already used the border box; block and floated ones were not resolved at all.

**Still wrong, not regressions:** an absolutely positioned `height: 100%` image in a positioned container whose height is auto keeps its
natural size, because the container's height is only known after the image is measured (main did the same).

**Evidence:** fifteen new cases (six vanishing frames, an SVG image, two min-height flex, the absolute image beside a flex item, five
content-box) fail before these commits; 4,483 image/replaced/flex/SVG/MathML/Acid tests pass after.

**From the review pass.** `HasALengthHeight` tested for a trailing `%`, so `height: calc(100% - 1pt)` counted as a length and the
image resolved against a cyclic height again; it uses `CssValueParser.DependsOnPercentage`, and `IsSizedByItsContent` treats a
`calc()` `flex-basis` with a percentage the same way. A `position: fixed` image is not wrapped like an absolute one, and resolved against
its parent block (or nothing); `PositionedBasis` resolves it against the root box, whose definite height is the page band (§10.1).
Both have tests that failed first.
