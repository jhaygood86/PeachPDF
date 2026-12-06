# Three WPT passes lost to #2544 were blank frames matching blank frames

The WPT gate on main failed by one pass each in css-grid, css-backgrounds and mathml after the real-iframes change. The tests lost were
`grid-item-overflow-offscreen-painting-001`, `background-margin-iframe-root` and `unique-identifier-1`: all iframe tests. Before #2544 an iframe painted nothing, so a test
and its reference (both iframes) matched by being blank. Once frames draw, each exposed a real gap:

- `FragmentPainter` skipped a fragment's whole subtree when all of its own rectangles were outside the clip. A descendant that spills out of it is now reached unless the box clips (`OverflowClip`).
- `GetScrollOffset` found only boxes; an element of a formula is not one. It falls back to the formula rectangle, and a frame scrolls to its address's fragment when it is laid out (`ScrollFrameToFragment`).
- The canvas background was always placed against the sheet. A continuous single page now passes the root element's box as the positioning rectangle and the sheet as the painting area; `PaintGradientLayer`'s "one tile as large as the origin" shortcut drew a single pad-extended brush, so it now tiles when the painting area reaches past the origin and the layer repeats.
- Found on the way: `Canvas.GetClip()` is in the space the clip was pushed in, not the current transform's, and the frame painter pushes its clip before moving into the frame. A background's repeat bounds (`BackgroundImageDrawHandler`) intersected that clip, which cut the first 10px off; they now use `ClipForCulling`, and the frame painter sets `UnboundedCulling` while it paints the page (otherwise a frame low on its page could have its content culled against a clip in the wrong space).

Evidence: the three tests pass; reftest gate no regressions on any module (css-grid 945, css-backgrounds 431, mathml 147); scripting tier no regressions; PeachBrackets.Tests, PeachBrackets.Engine.Tests and PeachPDF.Tests pass on net10.0. Floors were not raised (slack is there for a later change).
