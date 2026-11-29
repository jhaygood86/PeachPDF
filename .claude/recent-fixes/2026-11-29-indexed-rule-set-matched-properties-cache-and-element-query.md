# An indexed rule set, an ancestor filter, a matched-properties cache and `ElementQuery`

The cascade found a box's rules through string-keyed tag/class/id dictionaries and matched each candidate against a tree of selector objects; class tokens were split again for every check, and a descendant combinator walked up the tree for every candidate. Now (`CssData.RuleSet`, `CssData.RuleSet.cs`) each selector alternative is one `RuleData` in exactly one hashed bucket (id, class, tag, attribute, universal), holding a flat chain read from the subject toward the ancestors. `IdentHash` (case-folded FNV-1a) is a **prefilter**: differing hashes prove the names differ, equal ones prove nothing, and the final comparison still follows the document's case rules. See [docs/architecture.md](../../docs/architecture.md#finding-the-rules) for the design; the string-keyed gather is still in the engine as `GatherMatchedRulesLegacy`, the oracle of `IndexedRuleSetEquivalenceTests` and of `PEACHBRACKETS_VERIFY_RULESET=1`.

## What the numbers said (and did not)

Measured with `harness/PeachBrackets.Benchmarks --quick` on an otherwise idle machine, timing the engine's own `css.cascade` span:

| document | string-keyed | indexed + filter | + matched-properties cache |
|---|---|---|---|
| varied, ~21k elements, 2000 rules | 1,799 ms | 1,515 ms (-16%) | no gain (127 hits of ~19k lookups) |
| repetitive, ~17k elements, 60 rules | 88 ms | 80 ms | 51 ms (-42%), 16,985 hits of 17,004; cascade allocation 43 -> 29 MB |

- **The gather lists were never the allocation.** Cascade allocation on the varied document stayed at ~1.6 GB (76 KB per element) whatever finds the rules, so pooling the candidate buffers (planned) was not done: the cost is applying declarations and cloning styles.
- **The cache only pays on a page that repeats kinds of element.** On a document where nearly every element matches its own set of rules it is neutral, not harmful. Its first key held the parent's whole `ComputedStyle` by reference and got 96 hits of 19k; the apply steps read only whether the parent is a flex or grid container, and keying on that is what made the repetitive case work.
- **The ancestor filter does not pay in a query.** It costs ~0.5 ms of 2 ms per 19k elements to count names in and out, for one selector, where the cascade shares it across thousands of rules. `ElementQuery` has none (see its class comment).
- **`querySelectorAll` is about as fast as the walk it replaced** (-25% to +20% by selector), after walking the boxes directly instead of through `ICssDomNode.Children`, and while finding more: the old `ScriptNode` walk skipped anything inside an anonymous box (142 of 240 for `section.s3 li > a`).

## What running it found, and reading would not have

- The cache stored a style for an element whose declaration used `sibling-index()`: [invariant](../invariants/cascade-a-cache-keyed-on-the-matched-rules-cannot-see-what-a-declaration-reads-from-the-tree.md). Found by `PeachBrackets.Tests`, which only a run of every engine-dependent project covers.
- The index is built by several threads at once for the shared default `CssData`; build state in an instance field corrupted a dictionary only in the full suite: [invariant](../invariants/cascade-the-shared-default-cssdata-is-indexed-by-several-threads-at-once.md).
- Matching a pseudo-element subject makes a box before the ancestors are checked; the filter removed the spurious boxes: [invariant](../invariants/cascade-matching-a-pseudo-element-subject-makes-the-box-before-the-ancestors-are-checked.md). 251 of 265 showcases render byte-identically (volatile fields and the random font-subset tag aside); the other 14 differ from themselves between two runs of the unmodified build. `acid2` is the one with a different content stream.
- An inline `<math>` that has been settled keeps its elements outside the box tree, so an interface walk into one returned nodes `ScriptNode` could not wrap (`InvalidCastException`); `ElementQuery` has a boxes-only mode for the script host that walks only `CssBox.Boxes`. It must **not** skip a `<math>` subtree outright: while a script runs the math's elements are boxes (the host materializes them), and `mathml/` scripting reftests that insert math and call `getElementsByTagName` dropped 275 -> 246 on CI until the walk looked at the boxes it has. Only a run of the scripting WPT module shows this; the local cache of the WPT corpus lacked `mathml/` and the first local run missed it. The selector cache clears itself when full (a test asserting one selector stays cached failed on CI under parallel test classes).

## Not done

- Pooled candidate buffers (above). Sibling-sharing's extension to cousins (`SiblingStyles` stays: it decides before matching, the cache after).
- The string-keyed gather and index are not deleted: they are the A/B baseline of the benchmark and the oracle of the equivalence tests. Deleting them is a separate, safe step once nobody needs either.
- A cascade of a box on its own (a generated box, a partial restyle) has no ancestor filter, so it still makes the spurious empty `::before` box a rule's subject matches. Harmless (an empty inline box with `content: normal` paints nothing), unchanged from before, and it would take checking the ancestors before the subject for pseudo-element rules to remove.

## Evidence

Engine (20,729), scripting (559), `PeachBrackets.Tests` (1,476), `PeachPDF.Tests` (2,266, 9 skipped), Avalonia, Skia, Svg, WptRunner, Android/Apple logic, Win2D, WinUI and Media tests green in Release, and the first four in `PEACHBRACKETS_VERIFY_RULESET=1` mode (every box compares the indexed gather with the legacy one, every cache hit re-applies the declarations and compares). WPT gates (reftests, scripting reftests, DOM testharness) pass; `dom-nodes` is 12,446 -> 12,459 subtests against the branch's own base (+13, +4 files, from `:scope` and anonymous boxes). Diff coverage 91% (the engine project's own report omits the `PeachBrackets` package on this machine, so the number comes from the other three projects' reports). Whole solution rebuilds with 0 warnings.
