# Tables ignore `width: max-content` and `fit-content`

Intrinsic width keywords are parked for `GetBoxWidth`, which tables are not sized by; only `min-content` is rewritten
(`CssBox.ResolveCalcSizes`). Tracking issue #2605.
