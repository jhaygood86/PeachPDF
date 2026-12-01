# An HTML fragment of a declarative page is a shadow tree (`IContainer.Html`)

**Before** (v0.10.1): `IContainer.Html(...)` parsed the markup into boxes at the moment it was called, cascaded them on their own against the sheet given (or the defaults) and the fragment's own `<style>` elements, and spliced the finished boxes into the page's tree. A `<slot>` that was not filled stayed an inline box around its fallback content, and what a slot was filled with was an anonymous box.

**Now**: the block `Html(...)` makes is the host of a shadow tree: the markup is the shadow root's content, the style sheets (the one given and the fragment's own `<style>` elements) are that tree's own, as they were, and the boxes are made and styled when the page is loaded, with the user-agent sheet and the rest of an HTML document's cascade. What a caller puts into a `<slot>` is a child of the host assigned to that slot, so the page's own style sheet and inheritance reach it as they reach the rest of the page, and the content inherits from where the slot is in the fragment (a slot in a `<strong>` is bold). A link of the page to an `id` inside a fragment still works.

What a document author can see:
- In a tagged PDF, a `<slot>` is no structure element (it is `display: contents`, as in HTML), where an unfilled slot used to be a `Span` around its fallback content; and content filling a slot that stands between blocks of the fragment is in its own paragraph (an anonymous block), as in HTML, where it was loose. Nothing else of the structure tree changed, and no content stream of the showcases or of the pages the tests pin changed.
- A `<style>` in a fragment may set a `font-size`, and a heading or other element whose user-agent style is in `em` may be used: both threw a `NullReferenceException` before.
- `::before`, `::after` and `::marker` rules of the fragment's styles apply (see the shadow-tree note).
- `DocumentNode.Children` of the block that hosts a fragment holds only what a caller put into its slots until the page is loaded; the fragment's own nodes are in the host's shadow tree (they are its children afterward).

**Why**: one cascade for every document the engine styles, and a fragment's encapsulation (its sheet does not reach the page, the page's does not reach it) that is the standard's own instead of a flag on each box.
