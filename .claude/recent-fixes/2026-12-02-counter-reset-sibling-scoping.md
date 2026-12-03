# counter-reset scoping: sibling replace, no leak from a pseudo-element (#2533)

WPT `css/css-lists/counters-scope-001..004` failed: a `counter-reset` on a `::before` or a sibling leaked to later siblings, and
sibling resets nested (`1.1.1`) instead of replacing (`1 1 R 2 3`).

**Load-bearing idea** (CSS Lists 3 §4.4.1): the *set* of counters an element has comes from its parent, plus the previous sibling's
**own** counters for a name the parent lacks; the *values* come from the element preceding it in tree order, matched by counter
**creator**. `CssCounter` now carries `Creator` (the instantiating box), `Shadowed` (what a reset found in scope before it) and
`IsImplicit`. `ApplyCounterResets` drops the inherited counter from the `ParentScope` chain when its creator is the box itself or a
previous sibling (replace); `IsolatesCounter`/`TryGetOutgoingCounter` (style containment) must use `Shadowed`, not `ParentScope`,
because a replaced counter is no longer in the chain.

**Trap found by running it**: `DisplayContentsIntegrationTests.UnresetCounterIncrementedInsideAContentsElement_LeaksLikeThroughAPlainWrapper`
(read off Chrome 152) pins that a counter only incremented/set, never reset, stays in scope past the wrapper it was first used in. So
an `IsImplicit` counter still comes from the previous sibling's last descendant as before; only reset-created counters get the strict
spec scoping.

Evidence: Engine.Tests (20.8k) and PeachPDF.Tests green on net10.0; new `CounterScopeIntegrationTests`; css-lists WPT floor raised.
