# Popovers, ToggleEvent and a task queue move into the public DOM

**Landed on `feat/dom-tree` (nothing pushed).** The Popover API was script in `PopoverScripts.Source` (per-element
records in a WeakMap, two stacks, light-dismiss listeners) with one native (`setOpen`) that wrote
`Element.PopoverOpen`. A C# caller could not show, hide or toggle a popover, could not hear `toggle`, and
`PopoverOpen` was a public *setter* for a host to keep in step.

## What is where now

- `Dom/Popover.cs` (`Element`): `Popover`, `PopoverOpen` (getter only), `ShowPopover(source)`, `HidePopover()`,
  `TogglePopover(force, source)`, `PopoverTargetElement`, `PopoverTargetAction`. The two stacks, the
  hide-in-progress counter and the light-dismiss/Escape listeners are on `Document` (listeners are added on the first
  `ShowPopover` of a document, capture, so a page's own listeners on the document see the event after them).
- Invokers run from `Element.ActivationBehavior` (the activation target of a click), not from a document click
  listener, so `preventDefault()` on the click and a disabled button both work the way the standard says. A
  `button`/`input` with a form owner and a type other than `button` is not an invoker.
- `Events/ToggleEvent.cs`: public `ToggleEvent` (`OldState`, `NewState`, `Source`). The Jint `ToggleEvent` constructor
  makes the DOM one; a DOM-made one is wrapped with its three members.
- `Dom/TaskQueue.cs`, `Document.Tasks`: the standard's "queue an element task". `Scheduler` is told when the queue
  goes from empty to non-empty; `RunPending()` runs what is queued *now* with a microtask checkpoint after each task;
  what a task queues waits for the next run. The Jint host sets the scheduler to a timer of 0 ms on its virtual clock.

## Traps found by running it

- **The toggle event must be a task, not a microtask.** First version used `Microtasks.Enqueue` and the old script
  test (`a.showPopover(); b.showPopover()` hides `a`) saw two `toggle` events instead of one coalesced
  `closed>closed`: the Jint host runs a microtask checkpoint inside layout reads (`a.matches(':popover-open')` goes
  through one), which fired the first toggle before the second state change could replace it. A task cannot be
  fired from inside a script.
- Changing or removing the `popover` attribute of a showing popover hides it with a non-cancelable `beforetoggle`
  and a queued `toggle`, **without** running the "hide the popovers above it" part; this matches what the script did and
  what the WPT popover tests expect. Do not "fix" it to call `HidePopoverInternal`: that checks validity first and an
  element whose attribute is already gone is no longer a popover.
- `PopoverTargetElement = x` must set the attribute *then* store the element (a `popovertarget` attribute change clears
  the explicit one).

## Not done

- `dialog` `close` and the text control `select` events are still queued as microtasks; they are tasks in the standard
  and should move to `Document.Tasks` the same way.
- Focus restore on hide (`focusPreviousElement`) is accepted but unused, as it was in the script.
- Nothing is drawn in a top layer.

Verified: `PeachBrackets.Tests` 2132, `PeachBrackets.Scripting.Tests` 753, `PeachBrackets.Engine.Tests` 20918 (net10.0).
