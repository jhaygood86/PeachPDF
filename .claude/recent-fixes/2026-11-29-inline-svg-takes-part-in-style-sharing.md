# Inline SVG takes part in style sharing

After [custom properties were shared](2026-11-29-custom-properties-are-shared-until-a-box-writes.md), the other half of the cascade cost on a real page (arstechnica: a remake of about 2,500 elements, about 2,400 of them inline SVG children) was elements the matched-properties cache and sibling style sharing skipped as **foreign content**. The exclusion was written for "attribute names are case-sensitive" and covered MathML as well.

## What changed

- The exclusion now covers a **formula's** elements only (`DomParser.IsInsideFormula`: foreign content inside a `CssBoxMath`). A formula is laid out from attributes and text the style does not hold. Inline SVG is read from the box's style afterwards (the SVG renderer's source node reads the boxes), so an SVG element is as shareable as an HTML one.
- Case sensitivity is kept where it matters, by making the element signature stricter instead of excluding the elements: `HtmlTag.HasSameSignature` compares the **tag name exactly**. HTML names are lowercased when made, so nothing changes for them; `linearGradient` and `lineargradient` are no longer taken for the same element. Attribute names stay case-insensitive in the signature on purpose: a selector on a differently cased attribute is a different rule, and the rules that matched are part of what a shared style is found by.

## Evidence

- Four SVG documents joined the verify-against-a-full-cascade corpus (`SiblingStyleSharingTests.Documents`, which also feeds the cache-on-versus-off rendering comparison): shapes styled by rules and `:first-child`, case-sensitive element names, custom properties flowing into SVG (one element overriding), text with `use`. All verify.
- All 267 showcases are byte-identical with and without the change.

## Trap

A new exclusion for foreign content would not be noticed by any test that has no inline SVG; the four documents above are what would show a shared style that differs from a full cascade. If the SVG renderer ever reads something about an element other than its style (the way a formula does), exclude that case in `IsInsideFormula`'s neighborhood rather than all foreign content again.
