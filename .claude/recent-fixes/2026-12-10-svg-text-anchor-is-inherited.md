# SVG text-anchor is inherited

`BuildTextRunCore` read `text-anchor` with `ResolveStyledAttr`, which sees only the element's own declaration, so a `<tspan>` (or a `<text>` under `<g text-anchor>`) was `Start`; chunk alignment then uses the anchor of the chunk's first glyph's run (`SvgRenderer`), the tspan's.

- The anchor is threaded down the build in `FontContext.TextAnchor` (resolved in `ComputeFontContext` through `ResolveTextAnchor`), like `dominant-baseline`, and the run reads it from its parent's context.
- Rejected: `ResolveEffectiveValue(node, "text-anchor")` plus adding `text-anchor` to `InheritedSvgProperties`. It works for inline SVG (`CssBoxSvgSourceNode` has a `Parent`) but not for a standalone SVG, whose `XElementSvgSourceNode.Parent` is null unless animation is on; `SvgTextAnchorInheritanceTests` (standalone) failed with it.
- `text-anchor` is `CSS-OM only` in `css-properties.json` (no html/svg binding), so the generated inherited sets do not include it; nothing here depends on them.
- Evidence: `SvgTextAnchorInheritanceTests` (7 of 9 fail on the parent commit, the 2 override cases pass on both); PeachBrackets.Engine.Tests net10.0 green apart from two `CollapsibleWhitespaceTests` that fail on the parent commit too in this environment.
- Coverage trap: the diff-coverage gate gets PeachBrackets line coverage from PeachPDF.Tests only (the PeachBrackets.Engine.Tests coverlet run does not instrument PeachBrackets), so engine tests alone left the `start`/`end`/`initial` arms of `ResolveTextAnchor` reported uncovered (72.7%). `SvgTextAnchorInheritanceIntegrationTests` covers them through `PdfGenerator`, comparing the SVG's form XObject content with the anchor inherited and declared.
