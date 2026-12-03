# Allocations of the live-DOM pipeline brought below v0.10.1

Measured by the harness (`--benchmark --benchmark-iterations 10`, `meanBytes` per showcase, deterministic): the 250-showcase corpus went from 2065 MB to 1645 MB per pass (v0.10.1: 1996 MB). Showcases above v0.10.1: 243 to 1 (`table_header_repeat`, +325 KB of 12.4 MB). Method: `dotnet-trace collect --providers Microsoft-Windows-DotNETRuntime:0x1:5` (GCAllocationTick) on a single showcase for both builds, bytes grouped by the first PeachBrackets/PeachDrawing/PeachPDF frame, diffed per iteration. Timing on this machine is +-5 ms noise; bytes are not.

What mattered, largest first (each found by the owner diff, none by reading):
- `OpenTypeFontface.Compile` writes into one `MemoryStream` kept per thread (dropped above 8 MB) and allocates only the finished font's array. A stream that starts empty copies its way up; a presized one sized to "the last font" over-allocates for a document that mixes sizes (tried first, worse).
- `PseudoElementSelectorFactory._selectors` was an instance field built (a `HashSet`, `ToDictionary`, `ToFrozenDictionary`) for every `StylesheetParser`; it is static.
- `CssBox.PseudoSource` is a field of `CssBox`, not of `BoxRareState`: every `::before`/`::after` box allocated a ~1.5 KB rare state for it. It costs 8 bytes on every other box and the corpus still went down. A `CssBox` subclass would have been free but `GetType() == typeof(CssBox)` is how `HtmlDocument.IncrementalToggle` and `ProbeContent` pick plain boxes.
- Cascade: `ElementCascade` keeps one dictionary for the cascaded style and its declared flags (was two); `StyleTransitionCache` is bypassed while laying out (`HtmlContainerInt.IsLayingOut`), because layout does not change the DOM; the pending-var map, rule-match sinks and hint lists are reused; the flattened rule list is cached against `StylesheetNode.Mutations` (a global counter every mutator bumps) and the sheet identities.
- Parsing: an `@font-face` `src` is read from its tokens, once per rule; the CSS lexer's buffer is replaced when it has grown past 16 KB (clearing a multi-chunk `StringBuilder` allocates its whole length: data: URLs); inline-SVG `style` attributes are parsed once per distinct text (thread-static cache, 512 entries, a shared empty result).
- `LayoutTreeBuilder` records the box of a node only when a shadow root has a manual slot assignment (`ShadowRoot.AnyManualAssignment`, set before the assignment is stored).

Traps:
- Presizing `ElementCascade`'s dictionaries from the element count made the corpus slightly worse (not every element is styled); reverted.
- A single-entry or `ConditionalWeakTable` cache for `ParseStyleDeclarations` did nothing: the cost was a new empty dictionary per element without a `style` attribute.
- Python-written C# lost escapes (CS1010/CS1056) and `utf-8-sig` writes put a BOM on files that had none; check `git diff` for a first-line change after scripted edits.

Not done: the remaining +325 KB of `table_header_repeat` is two `HtmlTag`s (each with an attribute dictionary) per element, from the cascade and from `LayoutTreeBuilder.Build`. They are built under different rules (`xml:lang`, canvas placeholder size, matching overrides) and an `HtmlTag` is mutable, so sharing one is a correctness risk for about 0.8% of that document. `CssBox.LineBoxes` is an eager list on every box and is read in 183 places.
