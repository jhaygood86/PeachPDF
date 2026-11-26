# An element a script focuses matches :focus in the style the script reads

`element.focus()` and `element.blur()` already moved `document.activeElement`; the style a script reads back (`getComputedStyle`) now also has the `:focus` rules
applied to the focused element, and takes them away again on `blur()`.
