# The cascaded display is kept beside the one box generation changes

Phase 4's computed/used split, first cut. Box generation rewrites `Display` on boxes that stand for an element (block-in-inline splits, the wrapper of a block image, table-column children, auto-skipped content, a footnote body). Those are box-generation facts, not computed values. They now go through `CssBox.SetGeneratedDisplay`, which keeps the display the cascade settled in `BoxRareState.CascadedDisplay` (read as `CssBox.ComputedDisplay`); `Display` stays what layout reads, so non-script output is unchanged (267 showcases hash the same).

- The passes that look like rewrites but are computed-value rules per spec (`ResolveDisplayContents`, `BlockifyPositionedBox`, `NormalizeFlexOrGridItem`, `ComputeFloatToNone`) stay in the computed style; the layout engines' temporary swaps of `Display` (flex, grid, item content commit) restore it and are not recorded.
- `Float` and `Position` have box-generation rewrites too (`box.Position = Static` for the abspos image wrapper); not split yet - the same `SetGenerated…` shape applies when something reads them as computed.
- Only `ProbeComputedValue("display")` reads `ComputedDisplay` so far; the Element-owned style the plan wants builds on this.
