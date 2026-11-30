# Form control value, checkedness and selectedness live in the DOM

`FormValues` (microsyntaxes, sanitization) and `Element.Value/DefaultValue/Checked/ValueAsNumber/Options/SelectedOptions/SelectedIndex/Selected/RadioGroup` own the state `FormScripts.cs` used to keep in a per-element JS record. The Jint properties are faces over natives in `ScriptRuntime.FormState.cs`.

- A change of an input's `type` is handled in `Element.AttributeChanged` (`FormAttributeChanged`), using the old attribute value the mutation hook already carries, so the old `setAttribute`/`removeAttribute`/`type` monkeypatch is gone.
- Still in JS (next slices): constraint validation flags, `stepUp/stepDown`, text selection state (`rec(el).sel`), `valueAsDate`.
- A range with no usable value returns the unsnapped default (midpoint), as the script did.
- Checks: PeachBrackets.Tests 2094, Scripting 753, Engine 20,918 pass. WPT gates started in the background, not awaited.

## Constraint validation and stepping (follow-up)

`ValidityState`, `Element.Validity/WillValidate/ValidationMessage/CheckValidity/ReportValidity/SetCustomValidity/StepUp/StepDown` are the DOM's (`Dom/Validity.cs`); the script `ValidityState` and control methods read them through natives.
- `tooLong`/`tooShort` and `badInput` are never set: they need to know a user edited the value, which the DOM does not see (the script version never set them either, `userEdited` was never true).
- `pattern` uses .NET regex as `^(?:p)$`; the script version used the JS `v` flag, so exotic patterns can differ.
