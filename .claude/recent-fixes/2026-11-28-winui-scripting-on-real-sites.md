# Scripting in the WinUI view, found by loading arstechnica.com

`HtmlView.ScriptHost` (and the demo's "ScriptHost" knob, `--web <result> <url> --scripting` smoke mode, `scripts.log`) runs a real site's scripts. Loading a real page found what the WPT corpus never reaches:

- **`elementFromPoint` was O(boxes) per call** and a page's startup calls it in loops: a 4.4 GB memory-limit failure traced (through `ScriptMemoryConstraint`, which now reports the JS stack) to it. `ElementsAtPoint` keeps a hit table per `Document.Version`; `ScriptDocument.OrdinalOf` and `HtmlDocument.BoxOfOrdinal` cache their ordinal maps, so ordinal lookups are not tree walks either. Peak went to ~1 GB and the limit stopped firing.
- **`localStorage`, `sessionStorage`, `crypto.getRandomValues/randomUUID` and `performance.timing` did not exist** and a site's first script threw on them (`StorageScripts`).
- A scripted load runs `HtmlDocument.LoadAsync` on a thread-pool thread, with a measuring canvas per document made by the view (`MakeMeasuringCanvas`), because layout reads from scripts block on it.

Not done: a load still takes ~16-24 s with scripts, mostly timer callbacks that each re-lay out a full-page probe after DOM changes (a cheaper probe or a markup cache is the next step); one `TypeError ... 'endsWith'` of unknown origin and 17 timers past the 30 s virtual limit remain; UI input on a scripted view is not wired to `DispatchScriptInputAsync`.
