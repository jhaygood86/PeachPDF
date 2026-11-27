# Scripts can receive a screen's clicks and keys; element boxes snap to device pixels

`HtmlDocument.DispatchScriptInputAsync` delivers a click or a key to a document's live scripts (`JintScriptOptions.KeepAliveForInput`) and reports whether a script cancelled it,
whether the document changed, and where a followed link asks to go. A click on a `javascript:` link runs it, and `focus()` in a script gives the document its focus. The Avalonia
`HtmlView` sends clicks this way when the scripts are live. The background and border of a MathML element are snapped to device pixels, not CSS pixels, on a magnified canvas.
