# An inline-block alone on its line after `<br>` and before a block reports no rectangle

`<div><span class="sq"></span><br><span class="sq"></span><div>x</div></div>` with `.sq` an inline-block: the second inline-block has no entry in its `Rectangles` after layout, so `getBoundingClientRect` (`ProbeBounds`, which reads the line rectangle) answers its stale box at 0,0. Found through `mathml/relations/html5-tree/display-1.html` (3 subtests). It is not MathML-specific, and origin/main answers the same. The suspect is `DiscardLineBoxesFrom` removing the rectangle of a line that was discarded and laid again without the atomic inline being given its rectangle again.

Tracking issue: not yet filed.
