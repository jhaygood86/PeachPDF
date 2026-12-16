# An empty inline after a space stays on its line when the next word wraps

CSS 2.1 §9.4.2 and CSS Text 3 §5 put an empty inline that follows a space (a soft wrap opportunity) on the line of the word after it: when
that word wraps, the inline goes to the next line with it, its margin, border and padding included. This engine sends the inline's height
there (`PendingEmptyInlineExtent`), but its inline-axis padding and border were already added to the cursor on the earlier line, and its
border and background are drawn there too (`RecordEmptyInlineSpan` records the span on the line its padding was reserved on), at the end
of the earlier line. Chrome draws it at the start of the next line and pushes the word right by its padding.

Moving the padding means re-flowing the inline's inline-axis edges with the next word, a flow change that #2566 (painting empty inlines at
all) did not need. Drawing it where its space is keeps the painted line consistent with the layout.

Tracking issue: not yet filed.
