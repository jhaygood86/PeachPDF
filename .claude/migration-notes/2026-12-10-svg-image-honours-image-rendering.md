# SVG image honours image-rendering

Before: an SVG `<image>` ignored `image-rendering` (as an attribute, in CSS, or inherited from an `<svg>`/`<g>`), so its raster was always written with the PDF smoothing flag, and `image-rendering="pixelated"` drew it blurred. `optimizeSpeed`/`optimizeQuality` were rejected on HTML images too.

Now: an `<image>` resamples by its own or inherited `image-rendering` (from an `<svg>`, a `<g>`, or the HTML around an inline `<svg>`) exactly as an HTML `<img>` does (`crisp-edges`/`pixelated` write the image without the smoothing flag). The deprecated `optimizeSpeed` and `optimizeQuality` are accepted everywhere as `crisp-edges` and `smooth` (CSS Images 3 section 5.3). An `<image>` without `image-rendering` is unchanged.
