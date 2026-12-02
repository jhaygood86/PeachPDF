# Element sibling index; font-family out of the portable box dump

## The element sibling index (Linux Release perf failure)

With the box cascade gone, `:nth-child`, `:nth-of-type`, `:last-child`, `+`, `~` and `:has(+/~)` are answered on `Element` nodes whose
`Children` is the DOM's child list. `SiblingIndex.For` only indexed `List<CssBox>` and returned null for anything else, and the fallback is a
scan (plus `Node.IndexInParent`, a `List.IndexOf`), so a zebra-striped table was quadratic again (3000 rows 8.8 s, 12000 rows 87 s on the CI
runner; `SiblingIndexTests.ZebraStripedTable_CascadeIsNotQuadraticInRows`).

- `Node` keeps its children in `ChildNodeList` (Dom/ChildNodeList.cs): a thin list whose `Add`/`Insert`/`Remove` bump `Version`. Those three are
  the only mutation sites (`AppendChildQuietly`, `InsertNodes`, `DetachQuietly`), so a DOM index never has to guess: it is valid exactly when the
  version it was built at is the list's version. The box-list index keeps its prove-on-use checks, since `CssBox.Boxes` has no choke point.
- `SiblingIndex` is now over `ICssDomNode` (reference-equality dictionary, `Elements` is `List<ICssDomNode>`), keyed in a
  `ConditionalWeakTable<object, ...>` on the child list. `CssBox` still implements `ICssDomNode` (anonymous boxes, SVG/MathML ancestors), so the
  box branch stays.
- Release timing of that test after the change: 3000 rows 583 ms, 12000 rows 1519 ms (2.6x for 4x the rows).
- `PeachBrackets.Tests/DomSiblingSelectorMutationTests` checks every structural selector against a plain walk after insert, remove, a reorder that
  keeps count and both ends (the case a count/ends check would miss), and `innerHTML` replacement.

## font-family in the declarative box dumps (macOS-only failures)

`DeclarativeBoxDump.Style` replaced a `font-family` equal to `DefaultFontResolver.DefaultFont` by `<default>`. On macOS
`EngineTestDefaults` sets that default to "Arial" so Arial-calibrated fixtures stay on Arial, and the two ZUGFeRD showcases write
`FontFamily("Arial", ...)` explicitly, so only there did a builder-written "Arial" read as the machine default and vanish from the dump
(Windows default is Segoe UI, Linux a Liberation/DejaVu family). That moved `style.txt`'s `full-sha256` and the `pins.txt` style hash on macOS only.

The portable style dump (and its hash) no longer contains `font-family` at all; the family each box computes is a `font=` column of the geometry
dump, compared only with `PEACH_PIN_BOX_GEOMETRY=1` on the machine that recorded it. Goldens and style pins were re-recorded on Windows; the content
pins (what is written to the PDF) did not change.

Lesson: a property whose reading depends on the machine's default font must not be normalized against that default in a portable comparison;
leave it out of it.
