# The background and border of an image, frame or formula snap to whole pixels

**Before:** with `SnapBoxDecorationsToCssPixels` on, every box had its background, border and shadows snapped to whole pixels except a replaced element (`<img>`, `<object>`, `<iframe>`, inline `<svg>`, `<math>`), which painted them from the unsnapped rectangle. At a fractional position its background had a row or column of partial coverage on each edge, and a box laid over another let the one beneath show through that fringe.

**Now:** a replaced element's background and border land on whole pixels like those of any other box. Nothing changes with the option off, which is the default.
