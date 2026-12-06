# The page an iframe shows paints what a browser paints

Before: with real iframes (the page in a frame is drawn from its own layout), three cases drew something a browser does not.

- A box placed entirely off the page whose content spills back onto it (a grid with negative margins and an item larger than its area) was skipped with everything under it. Its overflow is now painted unless the box itself clips it.
- A frame whose `src` names a fragment (`page.html#target`) started at the top of its page. It now starts scrolled to the element, as far as the page can scroll, including an element of a MathML formula.
- On a continuous page (a screen document or an iframe's page) the root element's background was placed against the whole canvas, so `html { margin: 50px; background: linear-gradient(...) }` stretched the gradient over the frame. It is now placed against the root element's box and repeats over the canvas around it (CSS Backgrounds 3 section 2.11.2). A paged document still places it against the sheet.
