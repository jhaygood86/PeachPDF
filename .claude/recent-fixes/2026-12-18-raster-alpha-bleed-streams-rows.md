# Raster alpha bleed streams three rows instead of holding whole planes

The transparent-edge fix (#2602) made `RasterPlaneCodec.EncodeCore` build the whole straight-color plane (3 bytes/px) and alpha plane
(1 byte/px) of every non-opaque raster surface before filtering, so `AlphaBleed` could read the rows above and below. Measured with the
TestHarness `--benchmark` against its parent commit: `shadows_raster` 5.4 -> 12.3 MB, `modern_colors` 5.9 -> 13.1 MB, `cascade_layers`
2.7 -> 7.2 MB, `css_filter_raster` 6.6 -> 13.2 MB per render (corpus 1711 -> 1750 MB).

Now `AlphaBleed.ApplyRow` finishes one row from a window of three original rows (pooled buffers), and returns at once for a row with no
alpha-0 pixel. A row's bleed reads only alpha > 0 samples and writes only its own alpha-0 ones, so windowing the originals gives exactly what
the whole-plane `Apply` gives (`ApplyRowOverARowWindowMatchesApplyOverTheWholePlane`). Allocation is back at the pre-#2602 figures and all 268
showcase PDFs rasterize pixel-identically (PDFium) to the build before the change. Wall time was within run-to-run noise on this machine, so
no time claim is made.
