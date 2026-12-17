# A late Avalonia frame does not keep its tiles (#2625)

**Load-bearing idea.** A frame is painted with what the UI thread recorded for it (`PaintState`), but the tiles were marked as built for the
`_tilesGeneration` read when the paint began. A property changed between the two left tiles painted the old way and marked as the new way, and nothing
painted them again. The generation is now recorded in `PaintState` with the properties it goes with, and the tiles are marked with that.

**Found by a flaky test.** `LcdTextHasColoredFringesAndTheOtherModesDoNot(tiles: True)` failed once on a macOS runner with LCD fringes in grayscale text.
Most likely the window's own frame, still waiting, was painted between the mode change and the test's paint: forcing that order gives the same value.

**Cost.** A late frame can paint the tiles once more with the old state, and the next frame replaces them.

**Not affected.** The Android and Apple views record nothing for a frame: they read the view's state when they paint. Android clears its stale flag before it
paints the tiles, with the document lock held, so a change that comes in while it paints sets the flag again.

**Evidence.** `AFrameRecordedBeforeTheModeChanged_…` and `AFrameRecordedBeforeThePageBackgroundChanged_…` in `TextRenderingTests` paint a recorded frame
after the change; both failed before it.
