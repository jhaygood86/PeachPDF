# Custom properties are handed down by reference and copied by the first write

A page that sets CSS variables at the root (nearly every modern site) had its cascade run at about 0.25 ms per element, and none of the sharing the cascade has for the rest (the inherited-only text style, sibling style sharing, the matched-properties cache) reached it: each of the three refused an element whose **parent had custom properties**. Found by running arstechnica in the WinUI view: a remake of about 2,500 elements spent 510-640 ms in the cascade, and the matched-properties cache saw **0 hits and 0 misses** because no element was eligible (about 2,600 elements blocked by the parent's custom properties, about 2,400 by foreign content).

## What changed

- `CssBox.InheritStyle` hands the parent's dictionary down **by reference** (it used to copy it for every box). The one write path, `CssBox.CustomPropertiesForWrite()`, copies it first unless the box made the dictionary it holds itself (`_ownedCustomProperties`, compared by reference, so adopting another style, or inheriting again, can never make a box change a dictionary that others hold). The two places that wrote into it in place, the declaration of a custom property in `DomParser` and the animation applier, use it. Everything else reads, or assigns a whole new dictionary.
- The three exclusions are gone. They were there because every child had its own copy, so two styles could never be told equal; now the keys they are found by (the style the box came into the cascade with, and the parent's style) hold the dictionary's identity, so equal means the same custom properties. What is **stored** for others to take is limited to a box that declared none of its own (`DeclaresNoCustomProperties`: its dictionary is still its parent's instance). A box that declared one, or whose copy was filtered by an `@property` with `inherits: false`, is not stored.

## Result

arstechnica (idle machine, two runs each): load 21 s to 17 s; all layout-read work 12.5 s to 9.5 s; the in-place updates 4.1 s to 3.1 s (the reloads got faster too, as they run the same cascade).

## Evidence and traps

- The existing equivalence checks (`VerifySharedStyles`: every adopted style is compared with a full cascade) pass with the sharing on under a parent with custom properties; the three tests that pinned "never shared" now say the opposite (`AreSharedUntilTheChildWrites`, `AreSharedBetweenBoxesThatDeclareNone`, `StillSharesAmongSiblings`).
- All 267 showcases are byte-identical before and after (only the file URL a link carries differs, as the baseline was rendered from another directory).
- **Not done:** the other half of that page's cost is inline `<svg>` content (about 2,400 elements): foreign content stays out of the matched-properties cache and sibling sharing because its attribute names are case-sensitive, and the SVG renderer reads those boxes' styles, so they cannot be skipped.
- A wrong write path would show as one element's variable leaking into its siblings or parent: look for a new `CustomProperties[...] =` or `.Remove(` on a box's dictionary that does not go through `CustomPropertiesForWrite`.
