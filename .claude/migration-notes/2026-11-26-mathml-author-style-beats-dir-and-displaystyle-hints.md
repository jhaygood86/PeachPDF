# Author CSS wins over the dir and displaystyle attributes of math; mspace percentages are zero

`direction` and `math-style` set by an author on a `math` element now win over its `dir` and `displaystyle` attributes, which are presentational hints. A percentage
in the `width`, `height` or `depth` of an `mspace` is no length (it refers to nothing), so the space is empty in that dimension.
