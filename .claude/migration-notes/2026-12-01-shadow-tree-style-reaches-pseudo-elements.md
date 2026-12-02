# A shadow tree's style sheet now reaches the `::before`, `::after` and `::marker` of its elements

**Before** (v0.10.1): `<div><template shadowrootmode=open><style>li::before { content: "x" }</style><ul><li>one</li></ul></template></div>` made no `::before` box: the pseudo-element of an element in a shadow tree was matched by the document's style sheets only, so a rule of the shadow tree's own sheet that names a pseudo-element never applied (a rule on the element itself did).

**Now**: a pseudo-element is in the tree of the element it belongs to, so the shadow tree's own sheet applies to it, as `:host` and the element's own rules already did.

**Why**: a declarative page's HTML fragment is a shadow tree, and the fragment's `li::before` rules worked before it was. A page that has a shadow tree with such a rule in it, and relied on it doing nothing, will draw the generated content.
