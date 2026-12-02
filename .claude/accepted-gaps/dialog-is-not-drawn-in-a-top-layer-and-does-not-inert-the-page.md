# A modal dialog is state, not a top layer

`Element.ShowModal()` opens a `dialog` (the `open` attribute, `IsModalDialog`, the focus moved in, the focus given back on close, `close` and `cancel` events) and nothing else of the standard's modal behavior:
the page behind is not made inert, nothing is drawn in a top layer or over a `::backdrop`, `:modal` still parses and selects nothing (it is on the unmatchable list with `:popover-open`'s older siblings),
Escape does not send `cancel` (a host that gets the key calls `RequestClose`), `beforetoggle`/`toggle` are not fired for a dialog (the DOM has no `ToggleEvent` yet), and the `close` event is queued on the document's
microtasks, not as a task. A PDF has no viewport to be modal in; a screen host that wants the rest builds it on `IsModalDialog`.
