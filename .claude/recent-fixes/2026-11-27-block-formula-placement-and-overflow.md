# Block formula placement, overflow clip and the doubled padding

Found through `mathml/relations/css-styling/display-with-overflow`. Three separate causes, each only visible once the one before was out of the way.

- **Clip.** An element of a formula is painted by `MathElementFragmentPainter`, which draws what the element's layout draws *before* the generic
  `PaintBoxContent`, the only place a fragment's `OverflowClip` is pushed - so giving the element fragments the formula's own clip did nothing
  (tried first, measured: ink past the padding edge unchanged). The formula's own clip is pushed in `MathFragmentPainter.DrawContent` around
  both sweeps instead, with the same padding-box snapping the replaced-element painter uses.
- **Centering.** Lives in `CssBoxMath.ContentOffsetX`, added where element rectangles are computed (`TryGetElementRect`,
  `ElementRectsInPaintOrder`) and where the formula's own parts are drawn. Doing it in the line alignment (`ApplyHorizontalAlignment`) moved the
  whole `math` box, because a block formula is placed like a block image: the box is the unit. `Size.Width` is the *content* width: subtracting
  the padding again put the formula 7.5 pt off. The offset is snapped to a CSS pixel when the boxes are, else the glyphs differ by anti-aliasing.
- **Padding.** `FormulaFragments` and the base replaced paint add the box's top border and padding to the word's top, which is right for an inline
  formula (its word sits at the top of the border box) and wrong for a block one (its line starts at the content top); `GetElementBounds` was right
  and the pixels 5 px low. `CssBoxMath.ContentTopBelowWord` is the one place that says which.
