using MimeKit.Text;
using PeachBrackets.Dom;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PeachPDF;
using HtmlUtils = PeachBrackets.Html.Utils.HtmlUtils;

namespace PeachBrackets.Html.Parse
{
    /// <summary>
    /// Parses HTML to a DOM <see cref="Document"/> (or to the children of a fragment): the HTML Standard's tree construction run over nodes, as the
    /// standard writes it, with no box in sight. The parse that builds boxes (<see cref="HtmlParser"/>) is what this was ported from, and the
    /// reference its result is tested against.
    /// </summary>
    internal static partial class HtmlDomParser
    {
        /// <summary>Whether <paramref name="node"/> is an element that is not in the HTML namespace (SVG and MathML content).</summary>
        internal static bool IsForeign(this Node node) => node is Element { NamespaceURI: not Namespaces.Html };

        /// <summary>Parses a whole document.</summary>
        /// <param name="source">the HTML source</param>
        /// <param name="scripting">whether scripting is enabled for the document: <c>&lt;noscript&gt;</c> content is then raw text and the text of a <c>&lt;script&gt;</c> is kept</param>
        /// <param name="allowDeclarativeShadowRoots">whether a <c>&lt;template shadowrootmode&gt;</c> makes a shadow root of its parent</param>
        /// <returns>the document, whose <see cref="Document.Mode"/> is the one its DOCTYPE gives</returns>
        public static Document ParseDocument(string source, bool scripting = false, bool allowDeclarativeShadowRoots = true)
        {
            var document = new Document();
            Parse(source, document, isDocument: true, scripting, allowDeclarativeShadowRoots);
            return document;
        }

        /// <summary>
        /// Parses markup that goes into an element, as <c>innerHTML</c> does, and gives the node whose children it made. The element the markup goes into
        /// decides how it is read (a <c>td</c> is dropped outside a table), so the markup is parsed inside the ancestors that element needs and what
        /// the innermost of them holds is taken.
        /// </summary>
        /// <param name="markup">the markup</param>
        /// <param name="owner">the document the nodes belong to</param>
        /// <param name="context">the names of the elements to parse the markup inside, outermost first (empty for none)</param>
        /// <param name="declarativeShadowRoots">whether a <c>template</c> with a <c>shadowrootmode</c> attribute makes a shadow root of its parent</param>
        /// <returns>the holder of the nodes: a fragment, or the innermost context element</returns>
        public static Node ParseFragment(string markup, Document owner, IReadOnlyList<string> context, bool declarativeShadowRoots)
        {
            var holder = owner.CreateDocumentFragment();
            Parse(string.Concat(context.Select(name => $"<{name}>")) + markup, holder, isDocument: false, scripting: true, declarativeShadowRoots);

            Node inner = holder;
            foreach (var _ in context)
            {
                inner = inner.ChildNodes.OfType<Element>().FirstOrDefault() ?? inner;
            }

            return inner;
        }

        private static void Parse(string source, Node root, bool isDocument, bool scripting, bool allowDeclarativeShadowRoots)
        {
            var document = root as Document ?? root.OwnerDocument!;

            // A byte order mark is the encoding's, not the document's: a decoder that left one at the start would otherwise make it a character of the
            // page, and the first token that is not white space - which decides the mode - would no longer be the DOCTYPE.
            if (isDocument && source.StartsWith('﻿')) source = source[1..];

            var state = new ParserState(root) { IsDocument = isDocument, Phase = isDocument ? DocumentPhase.Initial : DocumentPhase.InBody };

            using var sourceReader = new StringReader(source);
            var tokenizer = new HtmlTokenizer(sourceReader) { ScriptingEnabled = scripting };

            while (tokenizer.ReadNextToken(out var token))
            {
                if (isDocument && state is { Phase: DocumentPhase.Initial, QuirksDecided: false } && token.Kind is not HtmlTokenKind.Comment
                    && !(token is HtmlDataToken { Data: { } lead } && IsInitialModeWhitespace(lead)))
                {
                    state.Mode = HtmlParser.DeterminesMode(token);
                    state.QuirksDecided = true;
                }

                switch (token.Kind)
                {
                    case HtmlTokenKind.Tag:
                        ParseHtmlTag((HtmlTagToken)token, state);
                        break;
                    case HtmlTokenKind.Data:
                        if (((HtmlDataToken)token).Data is { } data) ProcessText(state, data);
                        break;
                    case HtmlTokenKind.DocType:
                        if (isDocument && token is HtmlDocTypeToken doctypeToken)
                            InsertDocumentType(document, doctypeToken);
                        break;
                    case HtmlTokenKind.ScriptData:
                        // The text of a <script> element is what a script host runs; without one it is dropped.
                        if (scripting && token is HtmlDataToken { Data: { Length: > 0 } scriptText }) ProcessText(state, scriptText);
                        break;
                    case HtmlTokenKind.Comment:
                        if (token is HtmlCommentToken comment) InsertComment(state, comment.Comment ?? string.Empty);
                        break;
                    case HtmlTokenKind.CData:
                        break;
                    default:
                        throw new ArgumentOutOfRangeException();
                }
            }

            if (isDocument) FinishDocument(state);
            if (allowDeclarativeShadowRoots && state.SawShadowRootTemplate) AttachDeclarativeShadowRoots(root);

            // A source that ends before it has said anything has no DOCTYPE either (13.2.6.4.1, "initial": an end of file is quirks mode).
            if (isDocument) document.Mode = !state.QuirksDecided ? DocumentMode.Quirks : state.Mode;
        }

        private static void InsertDocumentType(Document document, HtmlDocTypeToken doctype)
        {
            if (document.Doctype is not null || document.DocumentElement is not null) return;

            document.AppendChild(document.CreateDocumentType(doctype.Name ?? string.Empty, doctype.PublicIdentifier ?? string.Empty, doctype.SystemIdentifier ?? string.Empty));
        }

        // A comment goes where a node does, except before the html element, where it belongs to the document.
        private static void InsertComment(ParserState state, string text)
        {
            var place = AppropriatePlace(state);
            var document = place.Parent as Document ?? place.Parent.OwnerDocument!;
            Insert(place, document.CreateComment(text));
        }

        private static bool IsInitialModeWhitespace(string text)
        {
            foreach (var c in text)
            {
                if (c is not (' ' or '\t' or '\n' or '\f' or '\r')) return false;
            }

            return true;
        }

        private static void ParseHtmlTag(HtmlTagToken token, ParserState state)
        {
            if (ParseHtmlTag(token, out var tagName, out var tagAttributes))
            {
                var lowerName = tagName.ToLowerInvariant();

                // </br> is a parse error that the tree builder answers as <br>, with no attributes.
                if (lowerName == "br")
                {
                    ProcessStartTag(state, new StartTag(tagName, lowerName, null, true));
                }
                else if (!HtmlUtils.IsSingleTag(lowerName))
                {
                    // Every unmatched end tag is a parse error the tree construction algorithm simply ignores, leaving the insertion point where it is.
                    ProcessEndTag(state, lowerName);
                }
            }
            else if (!string.IsNullOrEmpty(tagName))
            {
                var lowerName = tagName.ToLowerInvariant();
                var isSingle = HtmlUtils.IsSingleTag(lowerName) || token.IsEmptyElement;
                ProcessStartTag(state, new StartTag(tagName, lowerName, tagAttributes, isSingle));
            }
        }

        internal static void EnsureWithinMaxDepth(Node node)
        {
            var depth = 0;
            for (var ancestor = node; ancestor is not null; ancestor = ancestor.ParentNode)
            {
                if (++depth > HtmlParser.MaxElementDepth)
                {
                    throw new HtmlRenderException(
                        $"The document nests elements more than {HtmlParser.MaxElementDepth} levels deep, which the renderer does not support.",
                        HtmlRenderErrorType.HtmlParsing);
                }
            }
        }

        private static bool ParseHtmlTag(HtmlTagToken token, out string name, out Dictionary<string, string>? attributes)
        {
            var isClosing = token.IsEndTag;
            name = token.Name;
            attributes = null;

            if (!isClosing)
            {
                // A valueless attribute tokenizes with a null value, but the standard gives it the empty string; the first occurrence of a duplicate wins.
                var tokenAttributes = token.Attributes;
                if (tokenAttributes.Count > 0)
                {
                    attributes = new Dictionary<string, string>(tokenAttributes.Count, StringComparer.OrdinalIgnoreCase);
                    foreach (var attribute in tokenAttributes)
                        attributes.TryAdd(attribute.Name, attribute.Value ?? string.Empty);
                }
            }

            return isClosing;
        }
    }
}
