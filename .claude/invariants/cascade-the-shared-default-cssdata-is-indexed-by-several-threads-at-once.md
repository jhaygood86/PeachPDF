# The shared default `CssData` is indexed by several threads at once, so index construction must use no shared mutable state

`CssData.EnsureIndex` is lazy and unlocked, and the user-agent `CssData` (`DefaultCssDataCache`) is one object used by every document in the process. Two threads that lay out documents at the same time both find `_universalRules` null and both build the index. That has always been safe because each build works on **local** dictionaries and lists and publishes them at the end, the guard (`_universalRules`) last; the loser's copy is simply a duplicate.

**Trap:** any build-time state held in an instance field breaks it. The first version of the indexed `RuleSet` was handed to `IndexRules` through a `_indexingRuleSet` instance field. The symptom was not a wrong result but, in the full suite only, 9 unrelated tests failing with `InvalidOperationException: Operations that change non-concurrent collections must have exclusive access` from `RuleSet.File` (two writers on one `Dictionary`). Each test passed alone, which makes it look like a flaky test, not a defect.

So build state is `[ThreadStatic]` (or a local passed down), and the finished object is published to its field **before** the `_universalRules` guard is assigned.
