# Counter inheritance follows css-lists-3 §4.4.1 as written (#2533)

`CssCounterEngine.InheritAndApplyCounter` used to take the last descendant of the previous sibling as the whole inherited chain and
`ApplyCounterResets` always nested, so a counter created inside a sibling's subtree or on a pseudo-element leaked to later siblings.

**What it does now** (the spec text, exactly): an element's counters are the ones its *counter source* (previous sibling's counters, or
the parent's when there is none) holds that its *value source* (the element preceding it in tree order: the previous sibling's last
descendant, else the parent) also holds - same name **and** creator (`CssCounter.Creator`) - with the value source's values
(`InheritedCounters`, `GetPrecedingInTreeOrder`). A reset replaces the innermost counter when its creator is the box or a previous
sibling (`IsSelfOrPreviousSibling`), otherwise nests. `CssCounter.Shadowed` keeps what a reset found in scope, which style containment
restores (`ParentScope` no longer holds it after a replace).

**The tests disagree with the spec, deliberately not followed.** `css/css-lists/counters-scope-001..004` expect a sibling's reset (and a
`::before` reset) not to reach the next element; the spec text says it does. wpt.fyi 2026-12-03 (Chrome 158, Firefox 161, Safari 27.2):
Chrome fails 001, 004 and the legacy `CSS2/generated-content/content-counter-006..008`; Firefox and Safari pass all of them. Gecko's own
source (`nsCounterManager.cpp`) applies the parent-first rule to `list-item` only. No single rule passes all five groups. Decision: follow
the spec; 001..004 are in `wpt-expected-failures.json`.

**Behavior change** (`DisplayContentsIntegrationTests`): a counter that is only incremented, never reset, is instantiated on its first
incrementing element, so the element after a plain wrapper does not hold it and restarts (`1 2 1`); a `display: contents`
wrapper still carries a custom counter past it (`1 2 3`), as the WPT display-contents tests expect.

Evidence: Engine.Tests and PeachPDF.Tests green on net10.0; full WPT run: css2-generated unchanged at 239, css-lists 56 -> 67. The contents scoping stays list-item-only: scoping every counter to its `display: contents` element lost counter-order-display-contents and counter-reset-inside-display-contents, which browsers pass.
