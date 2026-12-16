using PeachBrackets.Css;
using PeachBrackets.Dom;
using PeachBrackets.Html.Dom;
using PeachBrackets.Html.Utils;
using PeachDrawing.Core;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Building
{
    /// <summary>
    /// The DOM a declarative page keeps beside its boxes: each node the page's builders make is also an element of this document (or a text node), and the properties set
    /// on it are the declarations of its <c>style</c> attribute in the order they were set. When the page is loaded the boxes are styled from these elements by the element
    /// cascade, as the boxes of an HTML page are, and what the builders set that is not style (a section's id, a picture) stays on the box they made.
    /// </summary>
    /// <remarks>
    /// The page's root block stands as the document's one element, since a document has room for one element only. A box and its element point at each other once the page is
    /// loaded (<see cref="LinkBoxes"/>).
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
            UnstyledElements.Add(rootElement);

            // The root box is a block, which no rule says here: an element with nothing declared is inline.
            Root.AddDeclaration("display", "block");
        }

        /// <summary>The document.</summary>
        public Document Document { get; }

        /// <summary>The binding of the page's root block.</summary>
        public DomBinding Root { get; }

        /// <summary>
        /// The elements no user-agent rule applies to. Most stand for a generic box of the builders (the page's root block, a container, a row, a run of text): they are
        /// <c>div</c>s only so that selectors have something to match, and keep the initial values, as an anonymous box does. The builders' images are here too (see
        /// <see cref="DocumentNode.AppendImage"/>). An element named by the builders (<c>td</c>, <c>a</c>, <c>thead</c>) or by the caller (a rename, which makes a new
        /// element) takes the default sheet.
        /// </summary>
        public HashSet<Element> UnstyledElements { get; } = [];

        /// <summary>The boxes of the hosts of HTML fragments, once the page is loaded.</summary>
        public List<CssBox> FragmentBoxes { get; set; } = [];

        /// <summary>The nodes that host an HTML fragment (see <see cref="DocumentNode.AppendHtmlFragment"/>): their shadow trees are made into boxes when the page is loaded.</summary>
        public List<DomBinding> FragmentHosts { get; } = [];

        /// <summary>
        /// Whether <paramref name="value"/> is one value of <paramref name="property"/> and so can be written into the <c>style</c> text as one declaration. The style text is
        /// joined, so a value that is more than one (<c>red; background-color: blue</c>) would be two declarations, where a value the property does not take is dropped. A
        /// value the registry can judge is judged by it; one it cannot (a custom property, <c>var()</c>, a CSS-wide keyword) must at least not end the declaration or open a block.
        /// </summary>
        /// <param name="renderContext">what values are read against</param>
        /// <param name="property">the property name</param>
        /// <param name="value">the value in CSS syntax</param>
        public static bool IsOneDeclaration(RenderContext renderContext, string property, string value)
        {
            if (CssPropertyRegistry.SupportsDeclaration(renderContext, property, value))
                return true;

            var quote = '\0';
            foreach (var c in value)
            {
                if (quote != '\0')
                {
                    if (c == quote) quote = '\0';
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c is ';' or '{' or '}')
                {
                    return false;
                }
            }

            // Only what the registry cannot judge is let through on that: a property it knows and rejects is a value that is dropped.
            return quote == '\0' && (!CssPropertyRegistry.IsKnownProperty(property.ToLowerInvariant())
                || value.Contains("var(", StringComparison.OrdinalIgnoreCase)
                || CssGlobalKeywords.TryParse(value.Trim(), out _));
        }

        /// <summary>Makes a binding for a node of the document.</summary>
        public DomBinding Bind(Node node)
        {
            var binding = new DomBinding(this, node);
            _bindings.Add(binding);
            return binding;
        }

        /// <summary>
        /// Points each box the builders made and the element made for it at each other, so the cascade of the element styles the box, and writes the direction a node left to
        /// its content as a declaration of the element, which the cascade reads as the builders' own.
        /// </summary>
        public void LinkBoxes()
        {
            // Bindings are in the order they were made, which has a parent before its children.
            foreach (var binding in _bindings)
            {
                if (binding.Node is not Element element || binding.Built is not { } box)
                    continue;

                element.PrimaryBox = box;
                if (box.HtmlTag is { } tag)
                    tag.Node = element;

                if (binding.PendingAutoDirection)
                {
                    binding.AddDeclaration("direction", BidiDirectionalityResolver.ScanForStrongDirection(box) ?? Keywords.Ltr);
                    box.PendingAutoDirection = false;
                }
            }
        }

        /// <summary>What is done to the boxes once the cascade has styled them: state that is style, which the element's style replaced.</summary>
        public void CompleteBoxes()
        {
            foreach (var binding in _bindings)
            {
                if (binding.Built is not { } box)
                    continue;

                foreach (var step in binding.AfterCascade)
                    step(box);
            }
        }
    }

    /// <summary>What a node of a declarative page is in the DOM beside it: its element, the box the builders made for it, and what the builders set that the element does not say.</summary>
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

        /// <summary>The node: an element (a node that holds text holds it in a child of the element).</summary>
        public Node Node { get; set; }

        /// <summary>The box the builders made for the node.</summary>
        public CssBox? Built { get; set; }

        /// <summary>For the host of an HTML fragment: the style sheets its shadow tree starts from (the sheet it was given, or the defaults), which its own <c>style</c> elements are added to.</summary>
        public PeachBrackets.Html.CssData? FragmentData { get; set; }

        /// <summary>Whether the node's direction is left to the first strong character of its content.</summary>
        public bool PendingAutoDirection { get; set; }

        /// <summary>Steps that need the box styled from its element, which replaces what the builders set on it as style.</summary>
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
