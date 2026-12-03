# A paragraph's top margin now collapses through its list item

Before, in `<li><p>text</p></li>` the paragraph's top margin was laid out inside the item, below the marker, so the number or bullet sat about one line above the text. Now (CSS 2.1 §8.3.1) the margin collapses through the item (when it has no top border/padding) and adds space above the item; the marker shares the paragraph's first line, as in browsers. Documents that worked around it with `li > p:first-child { margin-top: 0 }` render the same.
