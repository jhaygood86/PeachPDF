# What making window.scrollTo real exposed

`window.scrollTo` became a request to the host ([note](2026-11-27-window-scrollto-is-a-request-to-the-host.md)); running the whole WPT set then moved tests that passed
only because the page never scrolled. Each was a real defect, fixed rather than the floor lowered:

- **A body with `overflow: hidden` clipped at its own box.** The root's overflow, or the body's when the root declares none, belongs to the viewport (CSS Overflow 3 section 3.3); the
  element must not clip. `DomUtils.ClipsItsOverflow` now leaves out `MonolithicContent.IsViewportPropagationSource`. Gains: css-transforms +8/+9, css2-positioning +1/+3.
  It made `flexbox-definite-sizes-003` fail, which had passed because the body hid a 9999 px block (next point).
- **A single flex line was not held to the container's min/max cross size** (Flexbox 1 section 9.4 step 8): an auto-height row with `max-height: 100px` stretched its items to
  the tallest of them. `ClampToContainerCrossBounds`; css-flexbox 592 to 595.
- **The end of a line of a broken inline box was not snapped** (`SliceGeometry.SnapsEveryEdge` is now set for the horizontal pieces): overlapping content areas of
  adjacent lines (150 px on a 100 px pitch) blended an anti-aliased edge twice, which showed as bands of different strength that moved when the page scrolled.
- **Snapping gave up under any transform**; a host that scrolls by drawing under a translation of whole pixels is on the pixel grid (`DecorationPixelSnapping.OnThePixelGrid`).
- The runner rounds a scroll *down* to whole CSS pixels: a browser never scrolls past the end of the page, and nearest put the last line's edge on the viewport's last row.

Traps: `Display.Value` and `ActualDisplay` of an absolutely positioned box are both blockified; a measured browser (the pane here) clamps `scrollTo` and scrolls with `body { overflow: hidden }`.
