# Hidden and out-of-flow children of a MathML token, and display: contents children, do not take part in layout

An element inside a formula that is `display: contents` now computes to `display: none`, as MathML Core says, instead of lifting its children into the parent.
The text of an element inside a token that is `display: none`, absolutely positioned or fixed no longer counts as part of the token's text, and takes none of its width.
