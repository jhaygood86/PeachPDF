# Color under fully transparent pixels is bled from the visible neighbors (#2574)

A viewer filters an image and its `/SMask` separately, without premultiplying. `AlphaBleed` gives every alpha-0 pixel the
average of its non-transparent 3x3 neighbors (what Skia does).

Three places make color-plus-mask streams, and each needs it: `PdfImage.ReadBgraBitmap` (decoded),
`PeachImageSource.BleedTransparentColor` (the `PngAlphaSplit` pass-through) and `RasterPlaneCodec.Encode` (raster surfaces,
which unpremultiply to black under alpha 0 and never go through a PNG).

In the pass-through the color plane is rebuilt from a full decode, so nothing depends on how PeachImage filters its split
planes. A palette source with a fully transparent entry and partial alpha becomes RGB: one entry serves pixels with different
neighbors. A source with nothing to change keeps its bytes.

Not done: a color-key `/Mask` image (binary `tRNS`, GIF) has no soft mask and was left as is.
