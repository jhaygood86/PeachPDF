# Transparent images no longer get a dark fringe

**Before:** an image with fully transparent pixels stored as black (the usual PNG) could show a grey hairline along its
transparent edges in a PDF viewer, above all when drawn scaled. Raster effects (colored shadows and glows) could do the same.

**Now:** fully transparent pixels next to visible ones are embedded with the average color of those neighbors, so filtering
viewers have no black to mix in. Nothing visible changes. A PNG with partial palette transparency and fully transparent
entries is now embedded as RGB instead of an indexed image, so such a file can be somewhat larger.
