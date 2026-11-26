# Scripting: dataset is live, clipboard handlers, autofocus, supports()

`element.dataset` is now a live view of the element's `data-*` attributes (writing, deleting and listing reach the attributes); it was a copy. The `on<type>` properties
return a handler written as an attribute, and `oncopy`, `oncut`, `onpaste` and `ClipboardEvent` exist. After parsing, the first element with `autofocus` that can take the
focus does. `relList.supports()` and `sandbox.supports()` answer for the tokens of those attributes instead of throwing.
