# A script host is handed the DOM and the host services; the handles live in the Jint package

`IScriptHost.RunAsync` (and `LayoutCompletedAsync`, `DispatchInputAsync`, `EvaluateFunction`, `DocumentClosed`, the `ScriptApi` events) now take a `ScriptHostServices`; its `Document` is the public DOM the
scripts change, and `ScriptBox`, `BoxReport.Element`, `ScriptNavigation.Source`, `ScriptValue` nodes and `ScriptLayout.GetBoxes` use `PeachBrackets.Dom` types. `ScriptDocument`, `ScriptNode`, `ScriptNodeKind`,
`ScriptMutation` and `ScriptShadowRootOptions` are gone from `PeachBrackets` and live on as **internal** types in `PeachBrackets.Scripting/Internal/Facade`: the Jint runtime's own handles over the public DOM
(`ConditionalWeakTable<Node, ScriptNode>` replaces the internal `Node.Handle` slot). The Jint package therefore touches nothing but public API, and `PeachBrackets` has no `InternalsVisibleTo` for it.

What became public so the handles could be built on the DOM alone, each a stopgap with the work that retires it: `Element.AttachedShadowRoot` (the closed root: slotchange and shadow bookkeeping are still
script-side), `Element.PopoverOpen` (popover methods are still script-side), `Document.AttachWindow()`,
`Document.ParseFragment(markup, context, declarativeShadowRoots)`, `ScriptHostServices.ElementsInOrder()/NoteChanged()/ForDocument()/Document`.

Trap: `Node.SetOwner` followed only an *open* shadow root, so adopting a host did not move a closed root's nodes; it follows `AttachedShadowRoot` now. `ScriptNode` tests (`ScriptNodeApiTests`) moved to
`PeachBrackets.Scripting.Tests`, which can see the internal handles.

Follow-up (same day): the script processing model moved into the DOM (`Document.RunScriptsAsync`, `IScriptExecutor`, `Document.CurrentScript`): the document decides which scripts run (type/language,
connected, not already started), the order (not deferred in tree order, then deferred, looking again after each run) and fires `load`/`error`; the host only says whether it runs modules and external scripts,
fetches the text and runs the code. `Element.ScriptAlreadyStarted` is internal again and a clone copies it. Not done: running a script at its *insertion* (the document still finds an added script by looking
again after each run, as the runtime did), `async` ordering and parser-inserted/force-async flags. A page parsed with scripting off keeps no script text (`Document.ParseHtmlUnsafe`), which tests must know.

Follow-up: `slotchange` moved into the DOM (`Document.NoteSlotMutation`, `TrackSlotChanges`): the document keeps what each slot had, looks again after a change that can move a node between slots (child lists,
`slot`/`name` attributes, `assign()`), and fires the event (bubbling, not composed) from the document's `Microtasks`. It is armed by `AttachShadow`, by inserting a subtree that holds a shadow root, and by
`ScriptHostServices` for a parsed page; a parsed document used with no host and no `AttachShadow` must call `TrackSlotChanges()` first. The runtime's own snapshot/diff and `Node.FindSlot` (made public only for it) are gone.
Trap: building a shadow tree is itself a change, so the first checkpoint tells the slots what they came to.

Follow-up: focus moved into the DOM (`Element.Focus/Blur/IsFocusable`, `Document.FocusedElement/ActiveElement/RunAutofocus/SetFocusedElement`, `ShadowRoot.ActiveElement`): the focusable-area rules, the four focus events
(trusted, composed, with their related targets) and the retargeted `activeElement`. The focused element is the document's, not the services'; a move of the focus (by a script or by the host) only invalidates the
layout copy (`Document.FocusMoved`), it is not a change of the document. Autofocus runs from the runtime just before `DOMContentLoaded`. The popover port waits on forms and dialog (`.claude` order: dialog, forms, popovers).

Follow-up: the dialog element is in the DOM (`Element.Show/ShowModal/Close/RequestClose/ReturnValue/IsModalDialog`). It was never implemented in script (the popover code asked a flag, `__modal`, nothing set), so this
is new behavior, not a port; see `.claude/accepted-gaps/dialog-is-not-drawn-in-a-top-layer-and-does-not-inert-the-page.md` for what it leaves out.

Follow-up: the form owner and `form.elements` are the DOM's (`Element.Form`, `Element.FormElements`, `Element.IsFormListed`): the `form` attribute names the owner (and a name that is not a form means none, even inside one),
else the closest form above; `elements` is the listed controls of the form's tree it owns, in tree order, without image inputs. The form scripts (constraint validation, value and checkedness, selection) still call them
through `native.formOwner`/`native.formElements`; the constraint-validation port is next.
