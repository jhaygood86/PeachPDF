# Layout no longer leaves its answers in the declared sizes

A relayout of boxes laid out before must give what laying out new boxes gives (the in-place update of a scripted page relays out the same boxes). Two more things broke that:

- `calc-size()` sizes (and the keywords that are made into them: `width: fit-content` and the like) are rewritten by layout into the measured length, in the box's own `Width`/`Height`/min/max. The next layout found the length as the declared size, so a child that became narrower left a `fit-content` multi-column container as wide as before. The box now keeps what each size was before the rewrite and what replaced it (`_calcSizeResolutions`), and puts the source back, if the size still holds what layout wrote, when the next layout generation resolves them.
- Content in a multi-column container is made again with the whole container: a column spanner is hoisted by the builder out of the blocks it is in, and a block's contents made again would leave it where it was made. `RebuildContentsAsync` refuses it.

`ARelaidOutPage_IsWhatAFreshLoadOfTheSameMarkupGives` gained the fit-content case. Of the 22 scripting reftests that regress when in-place updates are trusted over a rebuild, 15 now pass (the multicol spanner, grid min-content and fit-content ones among them); lists display-type, bidi plaintext, table abspos and autospace edit are left.
