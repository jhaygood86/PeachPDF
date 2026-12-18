# A vertical column too long for its box starts at its start edge

**Before:** in `writing-mode: vertical-rl`/`vertical-lr`, a column longer than its box was still aligned as `text-align` said: under
`end` it was flush with the bottom and spilled past the top, under `center` it spilled past both.

**Now:** such a column starts at its box's start edge (the top, or the bottom under `direction: rtl`) and spills past the end edge only,
as horizontal lines already did, so `overflow: hidden` keeps its beginning visible.

**Why:** CSS Text 3 §6.1 start-aligns content that does not fit its line (issue #2571).
