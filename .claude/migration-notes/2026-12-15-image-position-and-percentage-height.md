# Images: exact position, and percentage heights on block, floated and absolute images

- **An image is drawn at the exact position of its box.** With `SnapBoxDecorationsToCssPixels` off (the default), an
  `<img>`, inline `<svg>`, `<object>`, `<video>`, `<canvas>` or `<iframe>` had its drawing origin rounded down to a whole
  point, so it sat up to 1pt (0.35mm) up and left of its box and could cover the top and left border it sits in. It is
  now drawn where its border and background say. A `<math>` formula keeps the rounding, which its parts are placed
  against. With `SnapBoxDecorationsToCssPixels` on, nothing changes.
- **A percentage `height` on a block, floated or absolutely positioned image resolves against its containing
  block.** It worked only for an inline image: `display: block` or `float` kept the natural size (or the size the
  width and the ratio gave), and an absolutely positioned image was not drawn. Each now takes the percentage of its
  containing block's height, as in browsers.
