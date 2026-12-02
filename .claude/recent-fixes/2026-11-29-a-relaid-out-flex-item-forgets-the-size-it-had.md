# A relaid-out flex item forgets the size it had

Laying out boxes that were laid out before (an in-place update of a scripted page) must give what laying out new boxes gives. Two things a flex item kept of its earlier layout broke that:

- `AlgorithmicDefiniteHeight`, set when the item was stretched to its line, stayed through the next generation, so a `height: 100%` box inside the item resolved against the old stretched height and kept the line (and the container) as tall as before. It is cleared with the pin at the start of the flex layout.
- `HeightBeforeItemPin`/`WidthBeforeItemPin` hold what the author wrote; a restyle that changes the author's value now updates them, or the unpin put the old value back over the new one.

Found by `ARelaidOutPage_IsWhatAFreshLoadOfTheSameMarkupGives`, which compares a changed page with a fresh load of the changed markup; it fixes `flex-wrap-006`, `overflow-auto-001` and one grid-lanes test of the 22 that fail when in-place updates are trusted over a rebuild. 16 remain (grid min-content, multicol column-span, list display-type, bidi plaintext, table abspos, autospace edit), so the displayed tree is still rebuilt after in-place updates.
