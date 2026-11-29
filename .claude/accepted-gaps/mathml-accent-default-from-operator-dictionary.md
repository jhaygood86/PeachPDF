# An over script that is an accent operator is not an accent unless `accent="true"` says so

`underover-parameters-4.tentative.html` (3 subtests) puts U+02D8 over a short base with no `accent` attribute anywhere and expects it set as an accent (`AccentBaseHeight`). MathML Core's `accent` attribute defaults to false and its operator dictionary has no accent property. Safari takes the MathML 3 dictionary's accent flag; Chrome (3 of 6) and Firefox (2 of 6) do not. The test is `.tentative`. `MathOperatorDictionary` has no accent data, so following Safari means adding that table.

Tracking issue: not yet filed.
