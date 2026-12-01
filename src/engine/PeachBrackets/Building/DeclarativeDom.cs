using PeachBrackets.Css;
using PeachBrackets.Dom;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Building
{
    /// <summary>
    /// The DOM a declarative page keeps beside its boxes: each node the page's builders make is also an element of this document (or a text node), the properties set
    /// on it are the declarations of its <c>style</c> attribute in the order they were set, and what a builder sets that is not style (a section's id, a bookmark, a
    /// picture, a list item's marker) is kept as a step to run on the box made from the element.
    /// </summary>
    /// <remarks>
    /// Nothing in the product reads this yet: the builders' own boxes are what lays out. It is the second description of the same page that
    /// <see cref="PeachBrackets.Html.HtmlContainerInt.SetDeclarativeDom"/> makes boxes from, which the tests compare box by box with the first. The page's root block stands as the document's one
    /// element, since a document has room for one element only.
    /// </remarks>
    internal sealed class DeclarativeDom
    {
        private readonly List<DomBinding> _bindings = [];

        public DeclarativeDom()
        {
            Document = new Document { Mode = DocumentMode.NoQuirks };
            var rootElement = Document.CreateElement("div");
            Document.AppendChild(rootElement);
            Root = Bind(rootElement);
            // The root box is a block, which no rule says here: an element with nothing declared is inline.
            Root.AddDeclaration("display", "block");
        }

        /// <summary>The document.</summary>
        public Document Document { get; }

        /// <summary>The binding of the page's root block.</summary>
        public DomBinding Root { get; }

        /// <summary>The boxes of the HTML fragments that were put in the boxes made from this DOM, which the page's style sheet has still to be matched against.</summary>
        public List<CssBox> GraftedFragments { get; } = [];

        /// <summary>Makes a binding for a node of the document.</summary>
        public DomBinding Bind(Node node)
        {
            var binding = new DomBinding(this, node);
            _bindings.Add(binding);
            return binding;
        }

        /// <summary>
        /// What is done to the boxes made from this DOM before the cascade: the state the builders set on them, and the direction a node left to its content, which is written
        /// as a declaration of the element so the cascade reads it as the builders' own.
        /// </summary>
        /// <param name="root">the root box made of the document</param>
        public void PrepareBoxes(CssBox root)
        {
            // Bindings are in the order they were made, which has a parent before its children.
            foreach (var binding in _bindings)
            {
                if (BoxOf(binding, root) is not { } box)
                    continue;

                foreach (var step in binding.BoxState)
                    step(box);

                if (binding.PendingAutoDirection)
                    binding.AddDeclaration("direction", BidiDirectionalityResolver.ScanForStrongDirection(box) ?? Keywords.Ltr);
            }
        }

        /// <summary>What is done to the boxes made from this DOM once the cascade has styled them.</summary>
        /// <param name="root">the root box made of the document</param>
        public void CompleteBoxes(CssBox root)
        {
            foreach (var binding in _bindings)
            {
                if (binding.AfterCascade.Count == 0 || BoxOf(binding, root) is not { } box)
                    continue;

                foreach (var step in binding.AfterCascade)
                    step(box);
            }
        }

        private static CssBox? BoxOf(DomBinding binding, CssBox root) =>
            binding.Node is Element element ? (ReferenceEquals(element.OwnerDocument?.DocumentElement, element) ? root : element.PrimaryBox) : null;
    }

    /// <summary>What a node of a declarative page is in the DOM beside it, and what the builders set on it that the DOM does not say.</summary>
    internal sealed class DomBinding
    {
        private readonly List<string> _declarations = [];

        public DomBinding(DeclarativeDom dom, Node node)
        {
            Dom = dom;
            Node = node;
        }

        /// <summary>The DOM the node is in.</summary>
        public DeclarativeDom Dom { get; }

        /// <summary>The node: an element, except for none of the bindings of a text node (a node that holds text holds it in a child of the element).</summary>
        public Node Node { get; set; }

        /// <summary>Whether the node's direction is left to the first strong character of its content.</summary>
        public bool PendingAutoDirection { get; set; }

        /// <summary>Steps that set state on the box made from the element, before the cascade.</summary>
        public List<Action<CssBox>> BoxState { get; } = [];

        /// <summary>Steps that need the box styled, after the cascade.</summary>
        public List<Action<CssBox>> AfterCascade { get; } = [];

        /// <summary>Adds a declaration to the element's <c>style</c> attribute, after the ones set before it.</summary>
        /// <param name="property">the property name</param>
        /// <param name="value">the value in CSS syntax</param>
        public void AddDeclaration(string property, string value)
        {
            _declarations.Add(property + ": " + value);
            if (Node is Element element)
                element.SetAttribute("style", string.Join("; ", _declarations));
        }

        /// <summary>Gives the element the text it holds in a text node: replaces what it held, or removes it when <paramref name="text"/> is null.</summary>
        /// <param name="text">the text, or null for none</param>
        public void SetText(string? text)
        {
            if (Node is not Element element)
                return;

            var existing = element.ChildNodes.OfType<PeachBrackets.Dom.Text>().FirstOrDefault();
            if (text is null)
            {
                if (existing is not null)
                    element.RemoveChild(existing);
            }
            else if (existing is not null)
            {
                existing.Data = text;
            }
            else
            {
                element.AppendChild(element.OwnerDocument!.CreateTextNode(text));
            }
        }

        /// <summary>Names the element otherwise: a new element with the attributes and children of the old one takes its place.</summary>
        /// <param name="tagName">the new element name</param>
        public void Rename(string tagName)
        {
            if (Node is not Element old || old.ParentNode is not { } parent)
                return;

            var renamed = old.OwnerDocument!.CreateElement(tagName);
            foreach (var attribute in old.Attributes.ToList())
                renamed.SetAttribute(attribute.Name, attribute.Value);

            while (old.FirstChild is { } child)
                renamed.AppendChild(child);

            parent.ReplaceChild(renamed, old);
            Node = renamed;
        }
    }
}
