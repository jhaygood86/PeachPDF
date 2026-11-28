# A `<template>`'s `<style>` is not a style sheet of the document, and a `<template shadowrootmode>` makes a shadow tree

The contents of a `<template>` were hidden boxes inside the document, so a `<style>` in one was collected as a style sheet of the document and styled it. It is no longer: template content is
not part of the document's style. A `<template shadowrootmode="open|closed">` whose parent can have a shadow root is now that element's shadow tree (its content is laid out in place of the
host's children, with the host's children where its `<slot>`s are), where before the content was never shown. A `<slot>` in a shadow tree is `display: contents`; elsewhere it is an unknown
element as before. `:host`, `:host()`, `:host-context()`, `::slotted()` and `::part()` select what the CSS Scoping specifications say, where they used to match nothing (a document's own `:host`
still matches nothing).
