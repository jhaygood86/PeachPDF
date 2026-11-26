# Inline elements inside a MathML token are part of its text

An HTML element inside a token (`<mi><span>x</span></mi>`) used to be skipped: the token measured empty and the element had no rectangle. The token's text now
includes what the element holds, and each such element takes the share of the token's width its text is of the whole. `insertAdjacentHTML` and `innerHTML`
on a token also keep such elements, which the fragment parser used to drop.
