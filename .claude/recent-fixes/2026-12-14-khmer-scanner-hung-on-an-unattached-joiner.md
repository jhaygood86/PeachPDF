# The Khmer syllable scanner hung on an unattached joiner

`broken_cluster` in HarfBuzz's Khmer grammar can match the empty string. The hand-written `KhmerSyllableScanner` picked
it from the first category alone (a joiner was listed as a possible start, with a doc comment saying it always consumed
something), so at a joiner with nothing to attach to it appended zero-length syllables until the process ran out of memory.

HarfBuzz never had this: its Ragel scanner takes the longest match and has `other = any`, so an empty match cannot win.
The scanner now takes `broken_cluster` only when it advanced, and otherwise falls to the one-glyph `NonKhmerCluster` rule,
which is that longest match. A test compares every category sequence up to length 4 with the grammar written as regular
expressions, and up to length 5 checks that the syllables cover the input once.

A guard alone would have left a quadratic scan: from each joiner of a long run, `xgroup` reads to the end of the run.
HarfBuzz's current file has a `joiner_run` rule for this (added after the commit the port was taken from), and the scanner
now does the same: it emits all but the last joiner of an unattached run and rescans from that one.

ZWJ hung the scanner too but never from HTML, because a ZWJ is given an Arabic joining form and a word with one skips the
Khmer shaper. That is a separate problem, not fixed by this change.

`UseSyllableScanner`, the only other syllable scanner, advances on every branch.
