# A nested list's items no longer count into the enclosing list's numbering (#2527)

`<ol><li>First<ol>…3 items…</ol></li><li>Second</li></ol>` numbered "Second" as 4.

**Cause.** `CssCounterEngine.GetLastChildInScope` finds the box whose outgoing `list-item` counter the next sibling inherits. It skipped a child that opens its own scope only when that child already held a counter with `IsNewScope`. Counters are resolved lazily, so a nested `<ol>` not yet reached had no counter, was not skipped, and the walk descended into it and returned the nested list's last item.

**Fix.** A child with no counter yet is also skipped when its effective `counter-reset` names the counter (`CounterNameAppears(GetEffectiveCounterReset(child), name)`). This is CSS Lists 3 §4.4: a counter created inside a preceding sibling's subtree is not in scope for the next sibling.

**Trap.** Any "is this child its own scope" test in this file must not depend on the child's counters having been resolved already; ask the style (`GetEffectiveCounterReset`), which also covers `<ol start>`/`reversed`.

Test: `ListItemCounterIntegrationTests.ANestedListsItems_AreNotCountedIntoTheEnclosingListsNumbering` (fails with 4. before the fix).

WPT: css-lists 56 -> 57 passes (floor raised). The other counter reftests still failing (counters-scope-001..004: a ::before or sibling reset leaks/nests instead of scoping) are a different mechanism, tracked as #2533.
