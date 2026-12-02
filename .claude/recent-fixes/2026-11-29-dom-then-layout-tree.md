# A document without scripts is parsed to a DOM, then to the layout tree

`DomParser.GenerateCssTree` no longer asks the parser for boxes when there is no script host and the syntax is HTML: `HtmlDomParser.ParseDocument` builds a `PeachBrackets.Dom.Document`, and `LayoutTreeBuilder.Build` makes the `CssBox` tree from it (each `HtmlTag.Node` / `Element.PrimaryBox` pair is the back-reference). Scripted and XHTML documents still use the box-building parsers; they move with the script layer.

What was found by running it, not reading it:
- **Math is not just a layout shortcut.** The inline `<math>` that the box parser keeps as `MathSourceElement`s (no boxes) is what the tagged-PDF formula file (the MathML source attachment) and `MathSourceTreeTests` read, so the builder rebuilds those source elements from the DOM when the subtree is plain MathML (`CanBeSource`); building boxes everywhere failed 12 tests that no showcase showed.
- **Output is the gate that matters here, not unit equality.** All 267 showcases render byte-identical (`tools/showcase-hashes.py`) and the WPT reftests meet their floors on the new path.
- A template's children belong in its `Content` fragment (the appropriate place for inserting a node), and the box tree wants them back as the template's children: both conversions are in the two files, and the parser test compares the DOM of both parsers, comments aside (the box parser drops them; the DOM parser keeps them).
- In `PeachBrackets.*` namespaces `Text` is the namespace `PeachBrackets.Text`: the engine files alias `DomText`.

Not done: comments and processing instructions never reach the box tree; the reload of a scripted document still reparses.
