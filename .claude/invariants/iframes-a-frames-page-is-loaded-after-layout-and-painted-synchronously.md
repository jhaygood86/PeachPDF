# A frame's page is loaded after the parent's layout, and its width is the phantom word's

- Paint never fetches: `HtmlDocument.LayoutAsync` loads every frame (`LoadFramesAsync`) after the parent's layout because the content-box size exists only then; `FrameFragmentPainter` requires the child's `PaintPageAsync` to complete synchronously.
- The width a frame's page is laid out at is the `ImageWord`'s, **not** `Bounds.Width`: an inline `<iframe>` has no box width of its own (the line holds it as a word), so `Bounds.Width` is just its borders. Using it laid the page out at 0 wide and the frame drew empty (found only through the CLI; the earlier tests used absolutely positioned frames, which have a box width). Keep a test with an inline frame.
- The origin comparison is `ScriptOrigin.Same` only; do not add another ad-hoc comparison.
