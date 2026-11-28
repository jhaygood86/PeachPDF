# A page a script changed is styled from the tree the script left, not from that tree written out as markup

Before, a document whose scripts changed it was written out as HTML and parsed again before it was styled. Now it is styled from a copy of the tree the scripts left, so the HTML
parser's repairs are not made a second time on a tree a script built: an implied `<tbody>`, a `<p>` closed by a `<div>`, adjacent text nodes (the copy joins them), foster-parented
content. A script that appends a `<div>` to a `<p>` now has a `<div>` inside a `<p>` in the laid-out page, as in a browser. A page the scripts left as it was is unchanged. The same applies to
the document the script's layout reads (`getBoundingClientRect`, `getComputedStyle`) are answered from.
