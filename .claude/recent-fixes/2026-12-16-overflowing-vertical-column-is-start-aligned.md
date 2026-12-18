# An overflowing vertical column is start-aligned (#2571)

**What was wrong.** CSS Text 3 §6.1 start-aligns a line whose content is longer than its box, whatever `text-align` says, so it overflows
the end edge only. Horizontal lines do (#2549, `ApplyRightAlignment`/`ApplyCenterAlignment`); vertical columns did not:
`ApplyVerticalFlushAlignment(toBottom: true)` pushed an overflowing column flush with the bottom, past its top (start) edge, and
`ApplyVerticalCenterAlignment` centred it across both. This closes the accepted gap #2570 left (its file is deleted here).

**The fix.** `ApplyVerticalTextAlignment` asks `ColumnOverflows` (content extent from `GetColumnContentExtent` against the box's client
extent, with a 0.001 tolerance) after `ResolveUsedAlignment`, and when it overflows uses `towardStart` instead: flush top, or flush bottom
when `InlineStartIsBottom` (`direction: rtl`). A justified overflowing column now takes that path too, rather than
`ApplyVerticalJustifyAlignment`'s early return that left it wherever the flow put it.

**Evidence.** `VerticalOverflowStartAlignmentTests` (8): `end`/`right`/`center`/justified under LTR start at the top, `end`/`left`/`center`
under RTL start at the bottom, and a column that fits is still aligned as declared. 7 fail with the check disabled; the control passes
either way.
