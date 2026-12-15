# Declarative documents take the default stylesheet

**Before** (v0.10.2): a page built with `PdfGenerator.CreateDocument` had no default styles. `table.Header(...)` and `Footer(...)` cells showed only once, though documented as repeating; a tagged document marked cells as paragraphs inside divisions; `Tag("h1")` changed only what selectors matched.

**Now**: the default stylesheet applies to every element with a real name: the parts of a table, a hyperlink and a container renamed with `Tag(...)`. Anonymous containers and images are unchanged.

- Header and footer groups repeat on each page.
- Every table gains a 2px gap between cells (visible between shaded or bordered cells), 1px cell padding where `Padding` is not set, and vertically centered cell content. Long tables can take more pages. `table { border-spacing: 0 }` in the document stylesheet removes the gap.
- Hyperlink text is blue and underlined. A color on the text inside the link leaves the underline blue; `a { color: ... }` changes both.
- `Tag("h1")`, `Tag("p")`, `Tag("ul")` and the like take the element's default size, weight and margins; `Tag("h1")` to `Tag("h6")` also add PDF bookmarks and `break-after: avoid`.
- Tagged PDF has `Table`, `TR`, `TD`, `THead` and `TFoot` structure.
