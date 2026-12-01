#nullable enable

using PeachBrackets.Dom;
using PeachPDF;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using HtmlConstants = PeachBrackets.Html.Utils.HtmlConstants;

namespace PeachBrackets.Html.Parse
{
    /// <summary>
    /// Parses an XHTML document with an XML parser into a DOM <see cref="Document"/>, as a browser does for a document served as <c>application/xhtml+xml</c>: the
    /// document must be well-formed (an error stops the parse), names are case-sensitive, an element is empty exactly when the markup says so, a CDATA section is
    /// text, no <c>html</c>, <c>head</c>, <c>body</c> or table section is made up, and the document is never in quirks mode. The tree a layout makes boxes from is the
    /// same one the script <c>DOMParser</c> would not give (<see cref="PeachBrackets.Dom.DomParser.ParseXml"/> keeps every node and ignores the DTD): this one is the
    /// one the engine lays out, so names, namespaces and what is dropped (comments, processing instructions, text outside the root) are what layout reads.
    /// </summary>
    internal static class XhtmlDomParser
    {
        private const string XhtmlNamespace = Namespaces.Html;
        private const string SvgNamespace = Namespaces.Svg;
        private const string MathNamespace = Namespaces.MathMl;

        // The most characters entity references may add: no real document needs a million characters from entities, and a text run that long costs a
        // great deal to shape.
        private const long MaxCharactersFromEntities = 1_000_000;

        /// <summary>The elements of an XHTML document that are open, and what the box made of each is: its name, and whether it is foreign content.</summary>
        private readonly record struct Open(Element Element, string Name, bool Foreign);

        /// <summary>Parses <paramref name="source"/> as an XHTML document.</summary>
        /// <param name="source">the document</param>
        /// <returns>the document, whose <see cref="Document.Mode"/> is always <see cref="DocumentMode.NoQuirks"/>: an XML document is never in quirks mode</returns>
        /// <exception cref="HtmlRenderException">the document is not well-formed XML, or its document element is not <c>html</c></exception>
        public static Document ParseDocument(string source)
        {
            ArgumentNullException.ThrowIfNull(source);

            if (source.StartsWith('﻿')) source = source[1..];

            var document = new Document { ContentType = "application/xhtml+xml", Mode = DocumentMode.NoQuirks };

            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Parse,
                XmlResolver = new XhtmlEntityResolver(),
                ValidationType = ValidationType.None,
                IgnoreComments = true,
                IgnoreProcessingInstructions = true,
                MaxCharactersFromEntities = MaxCharactersFromEntities,
                CloseInput = true,
            };

            try
            {
                using var reader = XmlReader.Create(new StringReader(WithExternalSubset(source)), settings);
                Build(reader, document);
            }
            catch (XmlException exception)
            {
                throw new HtmlRenderException(
                    $"The document is not well-formed XML: {exception.Message}", HtmlRenderErrorType.HtmlParsing, exception);
            }

            return document;
        }

        private static void Build(XmlReader reader, Document document)
        {
            var open = new Stack<Open>();
            var text = new StringBuilder();
            var sawDocumentElement = false;

            void FlushText()
            {
                if (text.Length == 0) return;

                var run = text.ToString();
                text.Clear();

                // Only white space can stand outside the document element, and there is no node for it.
                if (open.Count == 0) return;

                ContentOf(open.Peek().Element).AppendChild(document.CreateTextNode(run));
            }

            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Text:
                    case XmlNodeType.CDATA:
                    case XmlNodeType.Whitespace:
                    case XmlNodeType.SignificantWhitespace:
                        text.Append(reader.Value);
                        break;

                    case XmlNodeType.DocumentType:
                        FlushText();
                        if (document.Doctype is null && document.DocumentElement is null)
                        {
                            // The system identifier the document gave is what it is called; the one the entity list was reached by is ours.
                            var system = reader.GetAttribute("SYSTEM");
                            if (string.Equals(system, XhtmlEntityResolver.EntitiesUri, StringComparison.Ordinal)) system = null;
                            document.AppendChild(document.CreateDocumentType(reader.Name, reader.GetAttribute("PUBLIC") ?? string.Empty, system ?? string.Empty));
                        }

                        break;

                    case XmlNodeType.Element:
                    {
                        FlushText();

                        var isEmpty = reader.IsEmptyElement;
                        var ns = reader.NamespaceURI;
                        var isHtml = ns.Length == 0 || ns == XhtmlNamespace;
                        var parent = open.Count == 0 ? (Open?)null : open.Peek();

                        // An <svg> or <math> with no namespace of its own (an author who left off the xmlns) is read as inline SVG or MathML, as the HTML
                        // parser does, so what is inside it keeps the case it was written in (<linearGradient>, viewBox): the SVG and MathML builders match
                        // those names exactly. A browser would make it an unknown element; foreignObject takes HTML again.
                        var inForeign = parent is { Foreign: true } foreignParent && foreignParent.Name != "foreignObject";
                        var lowercase = isHtml && !inForeign;

                        if (!sawDocumentElement)
                        {
                            sawDocumentElement = true;
                            if (!(isHtml && string.Equals(reader.LocalName, "html", StringComparison.Ordinal)))
                            {
                                throw new HtmlRenderException(
                                    $"The document element of an XHTML document must be <html> in the XHTML namespace, not <{reader.Name}>.",
                                    HtmlRenderErrorType.HtmlParsing);
                            }
                        }

                        var name = NameOf(reader, ns, lowercase);
                        var foreign = IsForeignContent(parent, name, ns, isHtml, reader.LocalName);
                        var element = CreateElement(document, reader, name, ns, isHtml, foreign, parent);
                        SetAttributes(element, reader, lowercase);

                        // The root box and the box of each open element are the ancestors the box tree has; it is as deep as the HTML parser's.
                        if (open.Count + 2 > HtmlParser.MaxElementDepth)
                        {
                            throw new HtmlRenderException(
                                $"The document nests elements more than {HtmlParser.MaxElementDepth} levels deep, which the renderer does not support.",
                                HtmlRenderErrorType.HtmlParsing);
                        }

                        if (parent is { } p) ContentOf(p.Element).AppendChild(element);
                        else document.AppendChild(element);

                        if (!isEmpty) open.Push(new Open(element, name, foreign));
                        break;
                    }

                    case XmlNodeType.EndElement:
                        FlushText();
                        if (open.Count > 0) open.Pop();
                        break;
                }
            }

            FlushText();
        }

        // What an element's children are put in: the content of a template, as the standard has the XML parser put them.
        private static Node ContentOf(Element element) => element.Content ?? (Node)element;

        // The tag name a box carries: lowercase for HTML (the engine compares them that way), as written for SVG and MathML, qualified for anything else.
        internal static string NameOf(XmlReader reader, string ns, bool lowercase) =>
            lowercase ? reader.LocalName.ToLowerInvariant()
            : ns.Length == 0 || ns == XhtmlNamespace ? reader.LocalName
            : ns is SvgNamespace or MathNamespace ? reader.LocalName
            : reader.Name;

        // The namespace an element is made in: the one it says, except that an element in the HTML namespace (or in none) is SVG or MathML by its name (an <svg> or <math>) or by the foreign content around
        // it (what is inside an <svg> that left off its xmlns), and HTML otherwise.
        private static Element CreateElement(Document document, XmlReader reader, string name, string ns, bool isHtml, bool foreign, Open? parent)
        {
            string? elementNamespace;
            string qualifiedName;

            if (isHtml)
            {
                var lower = reader.LocalName.ToLowerInvariant();
                elementNamespace = lower == HtmlConstants.Svg ? SvgNamespace
                    : lower == HtmlConstants.Math ? MathNamespace
                    : foreign && parent is { } inside && IsInheritedNamespace(reader) ? inside.Element.NamespaceURI
                    : XhtmlNamespace;
                qualifiedName = name;
            }
            else
            {
                elementNamespace = ns;
                qualifiedName = ns is SvgNamespace or MathNamespace ? reader.LocalName : reader.Name;
            }

            // A name the DOM does not accept (the XML reader takes more than a DOM name does) stands for an element nothing styles.
            try
            {
                return document.CreateElementNS(elementNamespace, qualifiedName);
            }
            catch (DomException)
            {
                return document.CreateElementNS(elementNamespace, "x-unknown");
            }
        }

        // Whether the element has the namespace of the document, not one it (or its prefix) declares for itself: an <svg> with no xmlns of its own has HTML's, and so has what is
        // inside it, but a <div xmlns="..."> inside it says what it is.
        private static bool IsInheritedNamespace(XmlReader reader) =>
            reader.NamespaceURI.Length == 0 || (reader.Prefix.Length == 0 && reader.GetAttribute("xmlns") is null);

        // Whether the box made of an element with this name is foreign content (see CssBox, which keeps the same flag): an <svg> or <math> is, and so is what is inside one unless the
        // parent takes HTML again (foreignObject, an HTML annotation-xml, a MathML token).
        private static bool IsForeignContent(Open? parent, string name, string ns, bool isHtml, string localName)
        {
            var lower = localName.ToLowerInvariant();
            if (isHtml ? lower is HtmlConstants.Svg or HtmlConstants.Math : (ns == SvgNamespace && localName == HtmlConstants.Svg) || (ns == MathNamespace && localName == HtmlConstants.Math))
                return true;

            if (parent is not { Foreign: true } p) return false;
            if (p.Name == "foreignObject") return false;
            if (p.Name == "annotation-xml" && IsHtmlAnnotation(p.Element)) return false;
            if (p.Name is "mi" or "mo" or "mn" or "mtext" or "ms" && name is not ("mglyph" or "malignmark")) return false;

            return true;
        }

        private static bool IsHtmlAnnotation(Element annotation) =>
            annotation.GetAttribute("encoding")?.Trim() is { } encoding
            && (string.Equals(encoding, "text/html", StringComparison.OrdinalIgnoreCase) || string.Equals(encoding, "application/xhtml+xml", StringComparison.OrdinalIgnoreCase));

        private static void SetAttributes(Element element, XmlReader reader, bool lowercase)
        {
            if (!reader.HasAttributes) return;

            // The first of two attributes of one name wins (an HTML attribute name is lowercase, so ID and id are one).
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (var more = reader.MoveToFirstAttribute(); more; more = reader.MoveToNextAttribute())
            {
                var attributeNamespace = reader.NamespaceURI;
                var name = attributeNamespace switch
                {
                    "" => reader.LocalName,
                    Namespaces.XLink => "xlink:" + reader.LocalName,
                    Namespaces.Xml => "xml:" + reader.LocalName,
                    _ => reader.Name,
                };

                // An HTML attribute name is lowercase; an SVG or MathML one keeps its case (viewBox).
                if (lowercase && attributeNamespace.Length == 0) name = name.ToLowerInvariant();

                if (!seen.Add(name)) continue;

                try
                {
                    element.SetAttributeNS(attributeNamespace.Length == 0 ? null : attributeNamespace, name, reader.Value);
                }
                catch (DomException)
                {
                    // An attribute name the DOM does not accept is left out of it.
                }
            }

            reader.MoveToElement();
        }

        /// <summary>
        /// Gives a DOCTYPE with no external subset the one that holds the named character entities, so <c>&amp;nbsp;</c> works in a document
        /// that says <c>&lt;!DOCTYPE html&gt;</c> or names only a public identifier, as it does in a browser. A document with no DOCTYPE, or one
        /// that names its own system identifier, is left as it is (the resolver maps a DTD address to the same list).
        /// </summary>
        internal static string WithExternalSubset(string source)
        {
            var i = 0;

            // The prolog: white space, the XML declaration and other processing instructions, and comments.
            while (i < source.Length)
            {
                if (char.IsWhiteSpace(source[i])) i++;
                else if (At(source, i, "<?")) i = SkipTo(source, i + 2, "?>");
                else if (At(source, i, "<!--")) i = SkipTo(source, i + 4, "-->");
                else break;
            }

            if (!At(source, i, "<!DOCTYPE")) return source;

            i += "<!DOCTYPE".Length;
            i = SkipWhitespace(source, i);

            // The name.
            while (i < source.Length && !char.IsWhiteSpace(source[i]) && source[i] is not ('[' or '>')) i++;
            i = SkipWhitespace(source, i);

            const string external = " SYSTEM \"" + XhtmlEntityResolver.EntitiesUri + "\" ";

            if (i < source.Length && source[i] is '[' or '>')
                return source.Insert(i, external);

            if (At(source, i, "PUBLIC"))
            {
                i = SkipWhitespace(source, i + "PUBLIC".Length);
                var afterPublicId = SkipLiteral(source, i);
                if (afterPublicId < 0) return source;

                var next = SkipWhitespace(source, afterPublicId);
                // A system literal follows: the document names its own.
                if (next < source.Length && source[next] is '"' or '\'') return source;

                return source.Insert(afterPublicId, " \"" + XhtmlEntityResolver.EntitiesUri + "\"");
            }

            return source;
        }

        private static bool At(string source, int index, string text) =>
            string.CompareOrdinal(source, index, text, 0, text.Length) == 0;

        private static int SkipTo(string source, int index, string end)
        {
            var at = source.IndexOf(end, index, StringComparison.Ordinal);
            return at < 0 ? source.Length : at + end.Length;
        }

        private static int SkipWhitespace(string source, int index)
        {
            while (index < source.Length && char.IsWhiteSpace(source[index])) index++;
            return index;
        }

        // The index after a quoted literal that starts at index, or -1 when there is none.
        private static int SkipLiteral(string source, int index)
        {
            if (index >= source.Length || source[index] is not ('"' or '\'')) return -1;

            var close = source.IndexOf(source[index], index + 1);
            return close < 0 ? -1 : close + 1;
        }
    }
}
