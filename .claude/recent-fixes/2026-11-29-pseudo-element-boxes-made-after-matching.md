# Pseudo-element boxes are made after matching, not during it

Phase 4 of the DOM / layout-tree program starts by taking the side effect out of selector matching: `CssData.DoesSelectorMatch` used to add the `::before`/`::after`/`::marker` box (and mark `::first-letter`) to the element it was matching. It now appends a request to a thread-static list, and `GatherMatchedRules` (the outermost call) makes the boxes in request order once every rule has been matched. A call outside a gather (specificity lookups, tests) still makes the box at once, with no allocation.

- Why: matching must be a pure question of the element and its tree (the cascade will move onto DOM elements, which have no boxes to add to), and a probe (`_creationProbe`) already had to switch creation off for restyle comparisons.
- Evidence: 20736 engine tests, 1592/622/2266 other suites pass; all 267 showcases render the same with and without the change (the harness output differs from the older stored baseline hashes for `acid2` and `grid_replaced_items` either way, so that baseline predates something else on this branch).
- Not done: the box is still created in the cascade, not by the layout-tree builder from a per-element style set; that is the next step.
