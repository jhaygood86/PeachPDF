# A table's first row that does not fit under its header now moves to the next page with it

**Before:** a first body row taller than one line of text (a declared `height`, or wrapped text) near a page foot
stayed under the header and overflowed or was cut. Its bottom border could appear alone on the next page, and that
page had no repeated header. A table with a top caption moved by the same pre-check could leave the caption behind.

**Now:** the caption, header and first row move to the next page together, and the header repeats on every page the
table covers. Pagination of documents that hit this changes.
