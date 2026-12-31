# Diff coverage of the DOM-tree branch

The branch that made the DOM the engine's tree failed the 90% diff-coverage gate at 85% (1597 of 10795 changed lines
uncovered). What closed the gap, and the traps found on the way.

## `PeachBrackets.Engine.Tests` did not count toward the gate then

It does since 2026-12-29. A module initializer in that project loaded `PeachBrackets` and `PeachDrawing.Text` before coverlet instrumented them, so
coverlet left both out: they were in its default `--coverlet-exclude` list (seen with `--diagnostic --diagnostic-verbosity Trace`), and with an explicit list
`PeachBrackets.dll` was "Locked" on Windows. See [the invariant](../invariants/testing-a-module-initializer-that-names-an-engine-type-drops-it-from-coverage.md).

So on this branch, lines such as `DocumentNode.AppendElement` with attributes were covered by `DeclarativeDomMirrorTests` all along and still showed as
missing, and the tests listed below were put in `PeachBrackets.Tests` and `PeachBrackets.Scripting.Tests`, whose reports did have the engine.

Before a measuring run on Windows, shut the build server down (`dotnet build-server shutdown`) and run with `--no-build`, or `VBCSCompiler` holds the
assemblies.

## What was deleted

`ScriptSerializer` (its overloads were never called except one, which is now a direct `HtmlSerializer` call) and the
`HtmlSerializeOptions.PositionOf` media-fragment option nothing set. The box-to-DOM reader `DomFromBoxes` and the
`HtmlParser.ParseToDom` entry were only used by the parity tests of the DOM parser, so they now live in
`PeachBrackets.Engine.Tests` as a test reference (`AdjustForeignAttribute` stayed in the parser, which uses it).

## What was added

- `DomParsingRecoveryTests` (`PeachBrackets.Tests`): 141 sources with the root element the HTML parser must leave
  (tables with stray content, misnested formatting, selects, templates, foreign content, document structure), taken from
  the same corpus the box-parser parity test uses. The expected strings were produced by the DOM parser and are the
  box parser's answers (the two agree on every source); a handful were checked by hand against the standard's
  tree-construction rules. That one file covers about 190 lines of `HtmlDomParser.TreeConstruction`.
- Public DOM API tests in `PeachBrackets.Tests`: attribute map, forms and validity, ranges and selection, traversal,
  the XML serializer, CSSOM rule kinds, popovers, mutation observer options, event interfaces, XHTML documents,
  the declarative `DocumentNode` builders.
- `IncrementalLayoutEquivalenceTests` (`PeachBrackets.Scripting.Tests`): after a script changes the document, what it
  reads of the layout equals what a layout made only after the change gives. One scenario per shape that makes the
  incremental update refuse (a `:has()` rule, an inline, a shadow tree, a multi-column container, an animation, new
  style sheets...). It asserts the property, so a refusal reason added later is covered by adding a scenario, not by
  guessing the geometry.

## Traps

- A declaratively built box has no user-agent style: `AppendBlock()` is inline until `SetStyle("display", "block")`, and
  a filling image needs `width`/`height: 100%` inside a container with a definite size.
- `replaceSync` ignores `@import` (as the standard says), so an import rule is only reachable from a `style` element's
  sheet.
- `Document.CreateCDataSection` refuses `]]>`, so the XML serializer's CDATA check cannot be reached with it; only the
  invalid-character check can.
- `FindText` and `TextRuns` do not see text inside `svg` or `math`; check those documents by loading them without error
  and by their pages.
