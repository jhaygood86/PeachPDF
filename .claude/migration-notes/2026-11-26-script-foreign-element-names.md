# Elements the parser makes inside math or svg report their own namespace and name case

In a script, `tagName` of a parsed `<merror>` is `merror` (not `MERROR`), `localName` keeps its case and `namespaceURI` is the MathML (or SVG) namespace; they were reported as HTML
elements. `maction` shows its first child whatever `selection` says, and a row of only stretchy operators covers the largest of their natural sizes.
