using System;
using System.IO;
using System.Xml;

namespace PeachBrackets.Dom;

/// <summary>The kinds of markup a <see cref="DomParser"/> parses (the standard's <c>SupportedType</c>).</summary>
public enum DomParserType
{
    /// <summary><c>text/html</c>.</summary>
    TextHtml,

    /// <summary><c>text/xml</c>.</summary>
    TextXml,

    /// <summary><c>application/xml</c>.</summary>
    ApplicationXml,

    /// <summary><c>application/xhtml+xml</c>.</summary>
    ApplicationXhtmlXml,

    /// <summary><c>image/svg+xml</c>.</summary>
    ImageSvgXml,
}

/// <summary>Parses a string of markup into a new document (the DOM Parsing Standard's <c>DOMParser</c>). Scripts in the markup are not run.</summary>
public sealed class DomParser
{
    private const string ParserErrorNamespace = "http://www.mozilla.org/newlayout/xml/parsererror.xml";

    /// <summary>The media type a kind of markup is named by.</summary>
    /// <param name="type">the kind</param>
    /// <returns>the media type</returns>
    public static string MediaType(DomParserType type) => type switch
    {
        DomParserType.TextHtml => "text/html",
        DomParserType.TextXml => "text/xml",
        DomParserType.ApplicationXml => "application/xml",
        DomParserType.ApplicationXhtmlXml => "application/xhtml+xml",
        _ => "image/svg+xml",
    };

    /// <summary>The kind of markup a media type names.</summary>
    /// <param name="mediaType">the media type, exactly as the standard writes it</param>
    /// <param name="type">the kind</param>
    /// <returns>whether the media type is one that can be parsed</returns>
    public static bool TryParseMediaType(string mediaType, out DomParserType type)
    {
        switch (mediaType)
        {
            case "text/html":
                type = DomParserType.TextHtml;
                return true;
            case "text/xml":
                type = DomParserType.TextXml;
                return true;
            case "application/xml":
                type = DomParserType.ApplicationXml;
                return true;
            case "application/xhtml+xml":
                type = DomParserType.ApplicationXhtmlXml;
                return true;
            case "image/svg+xml":
                type = DomParserType.ImageSvgXml;
                return true;
            default:
                type = default;
                return false;
        }
    }

    /// <summary>Parses markup into a document. HTML is parsed as a browser parses a page. XML that is not well formed gives a document whose one element, <c>parsererror</c>, holds the message.</summary>
    /// <param name="markup">the markup</param>
    /// <param name="type">what kind of markup it is</param>
    /// <returns>the document</returns>
    public Document ParseFromString(string markup, DomParserType type)
    {
        ArgumentNullException.ThrowIfNull(markup);
        return type == DomParserType.TextHtml ? PeachBrackets.Html.Parse.HtmlDomParser.ParseDocument(markup, scripting: false) : ParseXml(markup, MediaType(type));
    }

    /// <summary>Parses HTML as the page of a browsing context (an iframe's) is parsed: scripting is enabled, so the text of a script is kept for a host to run and the content of a <c>noscript</c> is raw text. <see cref="ParseFromString"/> is for markup a script parses, which never runs.</summary>
    /// <param name="markup">the HTML</param>
    /// <returns>the document</returns>
    public Document ParseScriptedDocument(string markup)
    {
        ArgumentNullException.ThrowIfNull(markup);
        return PeachBrackets.Html.Parse.HtmlDomParser.ParseDocument(markup, scripting: true);
    }

    /// <summary>Parses XML into a document whose media type is the one given (any XML type: <c>image/svg+xml</c>, <c>application/mathml+xml</c>...). XML that is not well formed gives a document whose one element, <c>parsererror</c>, holds the message.</summary>
    /// <param name="markup">the XML</param>
    /// <param name="mediaType">the document's <see cref="Document.ContentType"/></param>
    /// <returns>the document</returns>
    public static Document ParseXml(string markup, string mediaType = "application/xml")
    {
        ArgumentNullException.ThrowIfNull(markup);
        ArgumentNullException.ThrowIfNull(mediaType);
        var document = new Document(isHtml: false) { Mode = DocumentMode.Quirks, ContentType = mediaType };
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(markup), settings);
            var stack = new System.Collections.Generic.Stack<Node>();
            stack.Push(document);
            while (reader.Read())
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                    {
                        var element = document.CreateElementNS(reader.NamespaceURI.Length == 0 ? null : reader.NamespaceURI, reader.Name);
                        var empty = reader.IsEmptyElement;
                        if (reader.HasAttributes)
                        {
                            // Each attribute keeps its namespace, prefix and local name (the xmlns declarations are in the XMLNS namespace).
                            while (reader.MoveToNextAttribute())
                            {
                                element.SetAttributeNS(reader.NamespaceURI.Length == 0 ? null : reader.NamespaceURI, reader.Name, reader.Value);
                            }

                            reader.MoveToElement();
                        }

                        stack.Peek().AppendChild(element);
                        if (!empty)
                        {
                            stack.Push(element);
                        }

                        break;
                    }

                    case XmlNodeType.EndElement:
                        stack.Pop();
                        break;
                    case XmlNodeType.CDATA:
                        if (stack.Count > 1)
                        {
                            stack.Peek().AppendChild(document.CreateCDataSection(reader.Value));
                        }

                        break;
                    case XmlNodeType.Text or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        if (stack.Count > 1)
                        {
                            stack.Peek().AppendChild(document.CreateTextNode(reader.Value));
                        }

                        break;
                    case XmlNodeType.Comment:
                        stack.Peek().AppendChild(document.CreateComment(reader.Value));
                        break;
                    case XmlNodeType.ProcessingInstruction:
                        stack.Peek().AppendChild(document.CreateProcessingInstruction(reader.Name, reader.Value));
                        break;
                    case XmlNodeType.DocumentType:
                        stack.Peek().AppendChild(document.CreateDocumentType(reader.Name, reader.GetAttribute("PUBLIC") ?? string.Empty, reader.GetAttribute("SYSTEM") ?? string.Empty));
                        break;
                }
            }
        }
        catch (XmlException error)
        {
            foreach (var child in System.Linq.Enumerable.ToArray(document.ChildNodes))
            {
                document.RemoveChild(child);
            }

            var failed = document.CreateElementNS(ParserErrorNamespace, "parsererror");
            failed.AppendChild(document.CreateTextNode(error.Message));
            document.AppendChild(failed);
        }

        return document;
    }
}
