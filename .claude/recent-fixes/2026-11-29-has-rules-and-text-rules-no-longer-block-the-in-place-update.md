# `:has()` rules and text rules no longer block the in-place update

Found by running the real page, not by reading: `--web https://arstechnica.com/ --scripting` in the WinUI example, with `ProbeRefusals` in `scripts.log`, showed 10 reloads and **0** in-place updates after the [class and text slice](2026-11-29-class-and-text-writes-update-the-probe-in-place.md). None of the reasons was among the ones that slice listed as "not done" (footnotes, `string-set`...). They were the gates themselves being too coarse:

- **`CssData.ReadsText`** matched `::selection`, `::highlight`, `:has`, `:read-only`, `:read-write` as well as `:empty`, `::first-letter`, `::first-line`, `:placeholder-shown`, `:blank`. Any page with a `::selection` rule (nearly all of them) was refused for every text or child-list write. A selection style is painted, never laid out; `:has` has its own flag; `:read-only` reads attributes. Only the five that read the element's text stay.
- **`ReadsStyleAttributeOrHas`** refused every change in a document with one `:has()` rule. Now the style-attribute selector keeps that flag, and `:has()` is judged by what it can change:
  - `CssData.HasSubjectTags` has, per `:has()`, what names the element it is asked of (a tag, `.class` or `#id`) and what it asks for (the first name in its argument). A rule can match only where both exist; `HtmlDocument.HasMatchable` looks for them in the boxes (the document as it was, attributes as they are now) and in the new DOM under the changed elements, and the **argument must be in the changed region** (the old boxes and the new DOM under the changed elements). A `:has()` with no name to key on (`:has(:not(...))`, a list, a subject with no tag/class/id) still sets `ReadsStyleAttributeOrHas`.
  - When it is matchable, `ScriptDocument` compares what each `:has()` **compound** matched when the copy last agreed with the tree with what it matches now (`HasMatchesNow`: only the subject-named elements are tried, the compound alone, no ancestors). Equal sets mean no rule changed what it styles, whatever the change was, and `HtmlDocument.ProbeHasOutcomesUnchanged` lifts the gate. Unequal (the argument really appeared or went) is still a reload.
- **Do not match the whole selector against the whole document for that**: the first version used `QuerySelectorAll(rule selector)` after every probe build and the load went 22 s → 45 s. `:has()` over every element is the expensive thing; the subject filter makes it a handful of elements.
- More elements are remade: `base`, `bdi`, `bdo`, `time`, `kbd`, `samp`, `var`, `dfn`, `ins`, `del`, `figure`, `noscript`, `template` (its content is not a child, so it holds no boxes), and up to 5000 elements instead of 500 (a remake costs what its elements cost; a reload costs the whole page).

## Not changed, and why

- An `<svg>` in the **HTML namespace** (`createElement('svg')`) is still refused: the builder keys on the tag name, and what it makes of one without the SVG namespace was not argued through.
- A `:has()` whose argument element really is added or taken out (`.fides-modal-content:has(.fides-modal-description)` on the page) still reloads, because the restyle cannot tell the load's own box adjustments from the rule's effect without the old cascade ([style slice baseline trick](2026-11-29-class-and-text-writes-update-the-probe-in-place.md)).

## Evidence

arstechnica: 12 reloads (18.0 s) → 5 reloads and 5 updates (updates 4.0 s of 12.6 s in all; an update costs about 0.8 s against about 1.7 s for a reload; the remaining reloads are the `<svg>` above and the one real `:has()` change). `ScriptDocument.ProbeUpdateTime` is logged beside the counts for this.
