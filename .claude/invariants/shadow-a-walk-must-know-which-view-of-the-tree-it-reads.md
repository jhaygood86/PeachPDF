# A walk over a tree with shadow roots must know which view it reads

A document with shadow trees has two views of one box tree (see [docs/architecture.md](../../docs/architecture.md#dom-tree-and-flat-tree-shadow-dom)): the **DOM tree** (a host's `Boxes`
are its light children until `ShadowTrees.Flatten` runs, and its shadow tree hangs off `ShadowRoot.Root`) and the **flat tree** (afterwards a host's `Boxes` are its shadow tree's, a slot's the
nodes assigned to it, and a light child no slot takes is in no list). A new whole-tree walk has to say which it wants, and what each choice costs:

- **Before `Flatten`** (parse, `NumberElements`, `CascadeParseStyles`, `PipelineClone`): `Boxes` does not reach a shadow tree. Go through `box.ShadowRoot?.Root.Boxes` as well, in the order
  an element, its shadow tree, its light children, or the ordinals stop agreeing with `ScriptHostServices.OrdinalOf` and a layout read or an input event lands on the wrong element.
- **After `Flatten`** (cascade, layout, paint, accessibility): `Boxes` is the flat tree. An element the DOM has but the flat tree does not (an unassigned light child, a slot's fallback while
  something is assigned) is in `DomChildren` and nowhere else; it has no style and no geometry.
- **Selectors and scripts** ask the DOM: use `DomChildrenOrBoxes` and `DomParentOverride ?? ParentBox` (`ICssDomNode.Parent`/`Children` already do). `ParentBox` of a slotted node is its slot.
- **Lookups by id** are per tree (`DomUtils.GetBoxById`/`BuildIdIndex` compare `TreeScope`): an id in a shadow tree is not the document's.
- **Disposal**: a box in the flat tree is owned by its flat parent; the DOM-only ones (`DomChildren` entries with no `ParentBox`) are disposed by the box that lists them, once.
  `ShadowRootInfo.Flattened` says which lists the root still owns.
- A `CssProxyBox` and a `display: contents` shell are in no `Boxes` list either; unwrap them in a new walk as the other invariants say.

The symptom of getting it wrong is quiet: ids that resolve to the wrong element, a `:nth-child` that counts the host's slotted children, text that is laid out twice, or a unit test that passes
because it never has a shadow tree in it.
