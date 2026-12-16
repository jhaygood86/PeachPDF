# Looking up a font source takes the font lock

`FontFactory.GetFontSourceByFontName` read `FontSourcesByName` without `FontLock`, while every writer of that dictionary holds it. A
`Dictionary` read during the resize of another thread's add can miss an entry that is there, so a font the process had already
registered could come back as not found. In a release build the caller, `LoadedTypeface`, then carries on with a null source.

- **Found by stress, not in a render.** With four threads looking one registered face up while another registers new ones, 20 of 20 runs
  missed it at least once. Nothing was missed in about 240,000 first uses of faces made by
  concurrent renders of real documents, so a render hits this very rarely.
- **The lock is re-entrant**, so the callers that already hold it are unaffected.
- **The other unlocked readers in `FontFactory` have no callers** (`GetFontSourceByTypefaceKey`, `HasFontSources` and the two
  `TryGet...ByTypefaceKey` methods), and were left as they are.
- Evidence: `FontFactoryConcurrencyTests`. It needs enough new faces to force several resizes: at 5,000 the old code failed 20 of 20 runs,
  at 2,000 it failed 18.
