# The default font came out monospaced in a container with only Noto fonts

`DefaultFontResolver.PickBestAvailableFont` falls back to the first of `FontSet.InstalledFamilyNames` when no Arial substitute is installed, and `FontResolver.SystemFamilyDisplayNames` listed the families in `FrozenDictionary` order. That order follows the hashes of the set of installed names, so it moved when a font was added: with only the two `NotoSansCJK-*.ttc` files it was Noto Sans CJK JP, and with `fonts-noto-core` added as well it was Noto Sans Mono CJK HK. `HtmlRenderContext` maps `Arial`, `Helvetica` and (without fontconfig) the generic families to that default, so whole documents drew in a monospaced CJK face.

- `TtfFontDescription` reads `post.isFixedPitch` as `IsFixedPitch`.
- `FontResolver.PreferredFamilyOrder` orders the system families proportional first, then by file path (ordinal), then by face index, independent of discovery order. `SystemFamilyDisplayNames` returns it, and `PickBestAvailableFont` takes the first name from the list rather than from a `HashSet`, whose enumeration order is not part of its contract.
- The `ResolveFace` last resort (`InstalledFonts.First()`, which gave a Bold face for a 400 request) takes the first family in that order at the nearest face.
- `FindFamilyCoveringCodepoint` stable-sorts proportional candidates ahead of monospaced ones after the ordinal sort, so `PickScriptAwareWinner`'s first-wins tie-break and the Common-script shortcut no longer land on a Mono family.

Found by running: `/BaseFont` of a document whose stack names no installed family, in a runtime-deps image with the Noto CJK collections and `fonts-noto-core`, was `Noto Sans Mono CJK HK` on main and `Noto Sans CJK JP` with the change; the stack naming a CJK family was unchanged in both.

Evidence: new tests in `SfntCollectionTests` (`LoadDescription_ReadsWhetherAFaceIsFixedPitch`, `PreferredFamilyOrder_PutsProportionalFamiliesFirst_ThenOrdersByFileAndFaceIndex`) and `FontResolverCodepointTests` (two proportional-over-monospaced tie-breaks) fail on main and pass with the change.
