# Declarative table headers repeat; declarative pages take the default sheet (#2589)

`Header()` did not repeat because css-tables-3 6.2 needs `break-inside: avoid`, which comes from the UA rule `thead, tfoot`, and the declarative cascade applied no UA rules at all (the group was also a `div`). Now the builder names the table's parts (`table`, `colgroup`, `col`, `thead`, `tfoot`, `tr`, `td`) and the cascade applies the default sheet to them.

**The load-bearing exception**: the builders' generic boxes are `div` elements only so selectors can match, so applying the sheet to them would make every one `display: block` (rich-text spans included). `DeclarativeDom.UnstyledElements` lists them and they take no UA rules. Images are in it too: the only UA rule for `img` tags it a `Figure`, and a figure with no alt text is written as an artifact, which would have dropped every built image from tagged PDF (the builder has no alt setter). `Tag(...)` makes a new element, which drops out of the set, so `Tag("div")` is a real div.

**Why the table parts all had to be named**: with only `thead`/`td` named, the tagged structure tree was `TD` under `Div` under `THead` under `Div`. Naming the table brings `border-spacing: 2px`; keeping it at 0 was offered and matching HTML was chosen.

Verified by the box and output dumps before and after, and by rasterizing the declarative showcases: only table spacing differs. No `tbody` is made for the body rows.
