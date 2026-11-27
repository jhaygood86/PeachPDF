# Text beside an element in a token is drawn; an mo that holds elements has the default operator properties

- A token with text next to an element (`<mtext>X<span></span></mtext>`, `<mo>(<span></span></mo>`) used to be as wide as nothing: the element is a block there
  and the text on either side of it had no anonymous block to be laid out in. It is now set, in order, with the element.
- An `mo` that holds elements as well as text no longer takes the operator dictionary's entry for its text. `<mo><span>(</span></mo>` had the dictionary's spacing for
  a prefix `(` (none); it has the default: 5/18 em either side, not stretchy (MathML Core 3.2.4.2: the content is not a string of characters).
