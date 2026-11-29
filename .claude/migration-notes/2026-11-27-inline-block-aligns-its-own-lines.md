# An inline-block aligns the inline content inside it

**Before:** an `inline-block` holding only inline content (text, spans) had that content flowed into the line of its parent. `text-align: right|center|justify|end` and `direction: rtl` on the box therefore had no effect on its text, which stayed at the left of the box.

**Now:** such a box is laid out as a box of its own when it sets one of those, or when it holds a `<math>` formula, so its lines are aligned against its own edges as a block's are. A box with none of these still flows into its parent's line, as before.
