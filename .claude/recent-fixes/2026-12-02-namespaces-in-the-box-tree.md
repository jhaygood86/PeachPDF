# Namespaces: the C# lookups, and the box tree reads the namespace in HTML pages too

**Idea.** After the one-live-DOM change the namespaces were already on `Element`/`Attr`; what was left of the "script side only" gap was (1) `LayoutTreeBuilder.Build` picked the box class by
local name alone for a page in HTML syntax (only the XHTML branch asked the namespace), so `createElementNS('urn:x','img')` was an image and `('urn:x','math')` a formula, and (2) the
lookups (`lookupNamespaceURI`, `lookupPrefix`, `isDefaultNamespace`, `getElementsByTagNameNS`, `hasAttributeNS`) existed only as script-side code.

**Done.** One rule for both syntaxes: tag name `XmlNameOf(element)`, box class from the factory only for `IsBoxFactoryName` (HTML namespace, `svg`, `math`), anything else a plain `CssBox`.
`PeachBrackets.Dom` got `Node.LookupNamespaceUri/LookupPrefix/IsDefaultNamespace` (the standard's locate-a-namespace walk), `Element.HasAttributeNS`, `Document/Element.GetElementsByTagNameNS`;
the script bindings call them instead of their own copies.

**Not done.** The HTML serializer still writes `LocalName` without a prefix (an HTML document has no prefixes); the XML serializer is namespace-aware.
Evidence: PeachBrackets.Tests, PeachBrackets.Engine.Tests, PeachBrackets.Scripting.Tests all green on net10.0.
