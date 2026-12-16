# An empty inline in a vertical writing mode gets no rectangle

An empty inline element is painted like any inline box (CSS 2.1 §10.8, Appendix E). In horizontal text the line states its rectangle from
the span the flow recorded (`CssLayoutEngine.StateEmptyInlineRectangles`, #2566). The vertical flow (`CreateVerticalLineBoxes`) is a
separate engine that records no such span, so an empty inline in `writing-mode: vertical-rl`/`vertical-lr` still has no rectangle of its
own, and its border and background are not drawn on its column. The same approach applies along the other axis; it was left out of #2566
because no report or test covers it.

Tracking issue: not yet filed.
