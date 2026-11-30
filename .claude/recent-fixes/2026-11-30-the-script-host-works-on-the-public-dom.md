# A script host is handed the DOM and the host services; the handles live in the Jint package

`IScriptHost.RunAsync` (and `LayoutCompletedAsync`, `DispatchInputAsync`, `EvaluateFunction`, `DocumentClosed`, the `ScriptApi` events) now take a `ScriptHostServices`; its `Document` is the public DOM the
scripts change, and `ScriptBox`, `BoxReport.Element`, `ScriptNavigation.Source`, `ScriptValue` nodes and `ScriptLayout.GetBoxes` use `PeachBrackets.Dom` types. `ScriptDocument`, `ScriptNode`, `ScriptNodeKind`,
`ScriptMutation` and `ScriptShadowRootOptions` are gone from `PeachBrackets` and live on as **internal** types in `PeachBrackets.Scripting/Internal/Facade`: the Jint runtime's own handles over the public DOM
(`ConditionalWeakTable<Node, ScriptNode>` replaces the internal `Node.Handle` slot). The Jint package therefore touches nothing but public API, and `PeachBrackets` has no `InternalsVisibleTo` for it.

What became public so the handles could be built on the DOM alone, each a stopgap with the work that retires it: `Element.AttachedShadowRoot` (the closed root: slotchange and shadow bookkeeping are still
script-side), `Element.PopoverOpen` (popover methods are still script-side), `Node.FindSlot(openOnly)`, `Document.AttachWindow()`,
`Document.ParseFragment(markup, context, declarativeShadowRoots)`, `ScriptHostServices.ElementsInOrder()/NoteChanged()/ForDocument()/Document`.

Trap: `Node.SetOwner` followed only an *open* shadow root, so adopting a host did not move a closed root's nodes; it follows `AttachedShadowRoot` now. `ScriptNode` tests (`ScriptNodeApiTests`) moved to
`PeachBrackets.Scripting.Tests`, which can see the internal handles.

Follow-up (same day): the script processing model moved into the DOM (`Document.RunScriptsAsync`, `IScriptExecutor`, `Document.CurrentScript`): the document decides which scripts run (type/language,
connected, not already started), the order (not deferred in tree order, then deferred, looking again after each run) and fires `load`/`error`; the host only says whether it runs modules and external scripts,
fetches the text and runs the code. `Element.ScriptAlreadyStarted` is internal again and a clone copies it. Not done: running a script at its *insertion* (the document still finds an added script by looking
again after each run, as the runtime did), `async` ordering and parser-inserted/force-async flags. A page parsed with scripting off keeps no script text (`Document.ParseHtmlUnsafe`), which tests must know.
