# getComputedStyle(...).display is the cascaded display

Before: a script's `getComputedStyle(el).display` read the display box generation had left on the element's box, so a block image (given a wrapper box, itself made inline), an inline element that held a block (split into block pieces), a table column's children and an element inside a skipped `content-visibility: auto` subtree reported what box generation made of them (`inline`, `block` or `none`) and not what the cascade computed.

Now: it reports the cascaded value (blockification and `display: contents` rules included). Layout and painting still read the generated display.

The same holds for `position` and `float`: an absolutely positioned image (whose wrapper is the positioned box) reports `absolute` and not `static`, a `position: fixed` box inside a `contain: layout` or `contain: paint` ancestor reports `fixed` and not `absolute`, and a float inside a math formula reports what the cascade computed.
