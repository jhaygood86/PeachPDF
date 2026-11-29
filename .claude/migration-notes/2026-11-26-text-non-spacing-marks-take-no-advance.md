# A non-spacing mark takes no room of its own

A combining mark (a character of the Unicode category Mn: a combining accent, a Thai or Burmese vowel sign above or below) that the font does not position
against its base used to be set as a letter of its own, one advance wide. It now takes no advance and is drawn back over the base before it, as browsers do, so
text such as `=` followed by U+0338 is as wide as `=` and a line holds more of a script that uses such marks. A font that positions its marks itself is unchanged.
