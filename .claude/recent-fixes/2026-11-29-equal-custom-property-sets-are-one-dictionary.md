# Equal sets of custom properties are one dictionary

A heap dump of a loaded arstechnica (561 MB of managed heap) showed 65 MB in `Dictionary<string,string>` entry arrays: 27 thousand dictionaries at about 2.4 KB each. They were the **custom properties** of elements: a utility CSS framework's reset declares about 50 variables (`--tw-*`) on every element, and each element that declares any made a dictionary of its own (a copy of its parent's plus its declarations), though thousands of them were equal.

After a box's cascade settles (`styleSettled:` in `DomParser.CascadeApplyStyles`, before its children are cascaded, so that they inherit the shared one by reference), a box that made a set of its own takes the one an earlier box ended up with when the two are equal (`HtmlContainerInt.InternCustomProperties`, a table by content hash, cleared with the tree; `CssBox.ShareCustomProperties`).

**The trap:** a box owns the dictionary it made (`CustomPropertiesForWrite` changes it in place while it is the box's own). The box that registers a set must stop owning it, or a later write by that box (an animation frame, a second declaration phase) would change the set for every box that shares it. `ShareCustomProperties` clears the owner mark before it interns; `ElementsThatEndUpWithTheSameCustomProperties_ShareOneSet_AndAWriteCopiesIt` pins both halves.

arstechnica (Release, heap after a full collection): 503 MB to 431 MB; peak working set about 920 MB to 822 MB. What is left of the heap is mostly the page's JavaScript (about 263 MB of syntax trees and engine objects), which the engine does not own.
