# A syllable scanner must always advance, in linear time

Every iteration of a syllable scanner's `Scan` must consume at least one category, and the whole scan must be linear in the
input. Its input is document text, so a scanner that does neither is a denial of service: `ក` followed by ZWNJ grew memory to
24 GB.

- A grammar rule that can match the empty string (`broken_cluster`) may be taken only when it consumed something. Do not
  decide from the first category that a rule will consume; test the end index it returns.
- Always have the catch-all: one category, one syllable (HarfBuzz's `other = any`).
- A rule that looks ahead over a repeatable category (joiners) and fails must not be restarted at each of them.
- Test with a sweep of every short category sequence (non-empty syllables covering the input once) and a very long run of
  each repeatable category, with a timeout.
