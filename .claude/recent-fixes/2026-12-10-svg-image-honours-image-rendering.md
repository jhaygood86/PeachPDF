# SVG image honours image-rendering

`SvgRenderer.RenderImage` drew the raster with `DrawImage(image, rect)`, so the image's own `Interpolate` (true) always decided; `SvgTreeBuilder.BuildImage` never read `image-rendering`.

- `ApplyCommon` resolves `image-rendering` (own, else inherited) into `InheritedPaint.ImageRendering`, like `shape-rendering`; `BuildImage` maps it with `ImageRenderingResolver` (the one the HTML painters use) into `SvgImageElement.Sampling`, and `RenderImage` passes it to `DrawImage`.
- An inline `<svg>` starts from its HTML parent's computed value (`ISvgSourceNode.InheritedImageRendering`, like `InheritedFontSizePx`), so `<div style="image-rendering: pixelated"><svg><image>` is pixelated as in a browser.
- `image-rendering` has no SVG registry entry, so `DeclaredOrInitial` would read `initial` as unset (keeping an inherited `pixelated`); `initial` is mapped to `auto` in `ApplyCommon` instead (`SvgImage_InitialResetsAnInheritedImageRendering`).
- Rejected: reading it with `ResolveEffectiveValue`. It does not inherit in a standalone SVG (`XElementSvgSourceNode.Parent` is null unless animation is on); `StandaloneSvgImage_HonoursAndInheritsImageRendering` covers that path.
- The SVG 1.1 aliases live in `Map.ImageRenderingModes` (one grammar for HTML and SVG). CSS Images 3 5.3 maps `optimizeSpeed` to `crisp-edges`, not `pixelated`.
- Not done: `<feImage>` still samples automatically; `BuildFeImage` has no inherited context to read it from.
- Evidence: the new `ImageRenderingIntegrationTests` cases (all SVG and alias cases fail on the parent commit); the `image_rendering` showcase gained an SVG `<image>` row (only the cell without `image-rendering` is written with `/Interpolate true`); PeachBrackets.Engine.Tests net10.0 green apart from two `CollapsibleWhitespaceTests` that fail on the parent commit too in this environment.
