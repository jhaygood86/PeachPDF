using PeachBrackets.Dom;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

// What the script binding needs to know about a document beyond what the DOM itself says: the services of the page the document belongs to, and the documents the scripts make.
internal sealed partial class ScriptRuntime
{
    /// <summary>The document a node belongs to: the node itself for a document.</summary>
    internal static DomDocument DocumentOf(DomNode node) => node as DomDocument ?? node.OwnerDocument!;

    /// <summary>The node an event target is, or null when it is not a node.</summary>
    internal static DomNode? AsNode(PeachBrackets.Dom.EventTarget? target) => target as DomNode;

    /// <summary>The services of a document of the page (the host's layout reads, fonts, images, media and network), made the first time a script reaches a document the page did not have.</summary>
    internal ScriptHostServices ServicesOf(DomDocument document) => document.StyleHost as ScriptHostServices ?? Services.ForDocument(document);

    /// <summary>The services of the document a node belongs to.</summary>
    internal ScriptHostServices ServicesOf(DomNode node) => ServicesOf(DocumentOf(node));

    /// <summary>Makes another, empty document that shares this page's resource loader: what <c>document.implementation</c> and <c>DOMParser</c> hand a script.</summary>
    /// <param name="html">whether it is an HTML document (otherwise an XML one)</param>
    /// <param name="withDocumentType">whether it starts with an HTML document type</param>
    /// <param name="contentType">its MIME type, or null for the default of its kind</param>
    internal DomDocument CreateDocument(bool html, bool withDocumentType, string? contentType = null)
    {
        var made = new DomDocument(html) { Mode = withDocumentType ? PeachBrackets.DocumentMode.NoQuirks : PeachBrackets.DocumentMode.Quirks };
        if (withDocumentType)
            made.AppendChild(made.CreateDocumentType("html"));

        if (contentType is not null)
            made.ContentType = contentType;

        ServicesOf(made);
        return made;
    }

    /// <summary>Parses HTML into another document, as a browser parses a page.</summary>
    internal DomDocument ParseDocument(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var parsed = new DomParser().ParseFromString(html, DomParserType.TextHtml);
        ServicesOf(parsed);
        return parsed;
    }

    /// <summary>Parses HTML as the page of an iframe: its scripts are kept and run.</summary>
    internal DomDocument ParseFramePage(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var parsed = new DomParser().ParseScriptedDocument(html);
        ServicesOf(parsed);
        return parsed;
    }

    /// <summary>Parses markup the way it is parsed for an element it goes into (or, with no context, for a document) and holds the nodes in a holder that is not in the tree.</summary>
    /// <param name="document">the document the nodes belong to</param>
    /// <param name="html">the markup</param>
    /// <param name="context">the element the markup goes into: in MathML, an element that closes itself (<c>&lt;mspace/&gt;</c>) is closed</param>
    /// <param name="declarativeShadowRoots">whether a <c>template</c> with a <c>shadowrootmode</c> attribute makes a shadow root of its parent (the HTML*Unsafe methods) or stays a template (<c>innerHTML</c>)</param>
    internal static DomFragment CreateFragment(DomDocument document, string html, DomNode? context = null, bool declarativeShadowRoots = false)
    {
        ArgumentNullException.ThrowIfNull(html);
        var parsed = document.ParseFragment(html, context, declarativeShadowRoots);
        if (context is null)
            return parsed;

        // The markup was parsed inside the element it goes into; what it made is taken out of that into a holder of its own.
        var holder = document.CreateDocumentFragment();
        foreach (var child in parsed.ChildNodes.ToArray())
            holder.AppendChild(child);

        return holder;
    }

    /// <summary>Gives the services of the page to a document the DOM parsed (what <c>DOMParser</c> hands a script).</summary>
    internal DomDocument FromParsed(DomDocument parsed)
    {
        ServicesOf(parsed);
        return parsed;
    }
}
