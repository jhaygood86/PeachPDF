using PeachBrackets.Dom;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using PeachBrackets.MathML;
using System;
using System.Collections.Generic;
using DomText = PeachBrackets.Dom.Text;
using DomShadowRootMode = PeachBrackets.Dom.ShadowRootMode;
using HtmlShadowRootMode = PeachBrackets.Html.Dom.ShadowRootMode;

namespace PeachBrackets.Html.Parse
{
    /// <summary>
    /// Makes the layout tree of a document from its DOM: a box for each element (of the subclass its tag asks for) and each run of text, the way the
    /// parser that builds boxes made them, and the shadow roots and template content of the DOM as the box tree holds them. The style cascade and
    /// the structural corrections then reshape this tree for layout; the DOM it was made from is left as it was, and each element and the box made
    /// for it point at each other.
    /// </summary>
    internal static class LayoutTreeBuilder
    {
        /// <summary>Builds the box tree of a document: a block root over the boxes of the document's children.</summary>
        /// <param name="document">the document</param>
        /// <param name="keepTokenText">whether a MathML token's text stays a child text box (a script reads the tree) and is not held on the element</param>
        /// <param name="mathAsSource">whether an inline <c>&lt;math&gt;</c> whose markup is plain MathML becomes source elements held by its box (the compact form
        /// layout reads, which nothing else needs to see) instead of boxes; a script that reads the tree wants boxes</param>
        /// <returns>the root box</returns>
        public static CssBox Build(Document document, bool keepTokenText, bool mathAsSource = false)
        {
            var root = CssBox.CreateBlock();
            AppendChildren(document, root, keepTokenText, mathAsSource);
            return root;
        }

        private static void AppendChildren(Node source, CssBox parent, bool keepTokenText, bool mathAsSource)
        {
            foreach (var child in source.ChildNodes)
            {
                switch (child)
                {
                    case Element element:
                        Build(element, parent, keepTokenText, mathAsSource);
                        break;
                    case DomText { NodeType: NodeType.Text } text:
                        AppendText(parent, text.Data, keepTokenText);
                        break;
                }
            }
        }

        private static CssBox Build(Element element, CssBox parent, bool keepTokenText, bool mathAsSource)
        {
            var attributes = element.Attributes.Count == 0 ? null : new Dictionary<string, string>(element.Attributes.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var attribute in element.Attributes)
                attributes!.TryAdd(attribute.Name, attribute.Value);

            var isSingle = element.IsHtmlElement && HtmlUtils.IsSingleTag(element.LocalName.ToLowerInvariant());
            var box = CssBox.CreateBox(new HtmlTag(element.LocalName, isSingle, attributes) { Node = element }, parent);
            element.PrimaryBox ??= box;

            if (mathAsSource && box is CssBoxMath math && !IsInsideMath(element) && CanBeSource(element))
            {
                Fill(math.BeginSource(), element);
                return box;
            }

            // What the DOM holds in a template's content is what the parser leaves as the template's children.
            AppendChildren(element.Content ?? (Node)element, box, keepTokenText, mathAsSource);

            if (element.AttachedShadowRoot is { } shadow)
            {
                var info = box.AttachShadowRoot(shadow.Mode == DomShadowRootMode.Open ? HtmlShadowRootMode.Open : HtmlShadowRootMode.Closed);
                info.Declarative = true;
                info.DelegatesFocus = shadow.DelegatesFocus;
                info.Clonable = shadow.Clonable;
                info.Serializable = shadow.Serializable;
                info.ManualSlotAssignment = shadow.SlotAssignment == SlotAssignmentMode.Manual;
                AppendChildren(shadow, info.Root, keepTokenText, mathAsSource);
            }

            return box;
        }

        private static bool IsInsideMath(Element element)
        {
            for (var ancestor = element.ParentNode; ancestor is not null; ancestor = ancestor.ParentNode)
            {
                if (ancestor is Element { LocalName: "math", NamespaceURI: Namespaces.MathMl }) return true;
            }

            return false;
        }

        // Whether the markup under a math element is what the source tree takes: MathML elements only, the HTML a token may hold being the part that is not.
        private static bool CanBeSource(Element math)
        {
            foreach (var child in math.ChildNodes)
            {
                if (child is Element element && !CanBeSourceElement(element)) return false;
            }

            return math.AttachedShadowRoot is null;
        }

        private static bool CanBeSourceElement(Element element)
        {
            if (element.NamespaceURI != Namespaces.MathMl || !HtmlParser.MathElementNames.Contains(element.LocalName) || element.AttachedShadowRoot is not null) return false;

            // A token holds HTML apart from mglyph and malignmark, and the source tree does not.
            var token = MathSourceElement.IsTokenName(element.LocalName);
            foreach (var child in element.ChildNodes)
            {
                if (child is not Element inner) continue;
                if (token && inner.LocalName is not ("mglyph" or "malignmark")) return false;
                if (!CanBeSourceElement(inner)) return false;
            }

            return true;
        }

        private static void Fill(MathSourceElement current, Element source)
        {
            foreach (var child in source.ChildNodes)
            {
                if (child is Element element)
                {
                    var attributes = element.Attributes.Count == 0 ? null : new Dictionary<string, string>(element.Attributes.Count, StringComparer.OrdinalIgnoreCase);
                    foreach (var attribute in element.Attributes)
                        attributes!.TryAdd(attribute.Name, attribute.Value);

                    Fill(current.AddElement(new HtmlTag(element.LocalName, false, attributes) { Node = element }), element);
                }
                else if (child is DomText { NodeType: NodeType.Text } text)
                {
                    current.AddText(text.Data);
                }
            }
        }

        private static void AppendText(CssBox parent, string text, bool keepTokenText)
        {
            // A MathML token's text stays on its element (see CssBox.ForeignText).
            if (!keepTokenText && parent.TryAbsorbForeignText(text)) return;

            var box = CssBox.CreateBox(parent);
            box.Text = text;
        }
    }
}
