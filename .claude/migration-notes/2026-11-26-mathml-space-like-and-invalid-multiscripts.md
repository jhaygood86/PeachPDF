# mphantom and menclose can be space-like; an invalid mmultiscripts lays out as an mrow

`mphantom` and `menclose` whose children are all space-like are now space-like themselves, so an operator next to one gets the spacing it would next to an `mspace`.
An `mmultiscripts` whose children are not a base followed by pairs of scripts (optionally with one `mprescripts` before more pairs) now lays out as an `mrow` of them.
