using PeachBrackets.Dom;
using System;
using System.Collections.Generic;

namespace PeachBrackets.ScriptHosting;

/// <summary>Which shadow trees <see cref="ScriptSerializer"/> writes: the serializable ones, and the roots it was told to write whatever they are.</summary>
/// <param name="Serializable">whether a shadow root that is serializable is written</param>
/// <param name="Explicit">the shadow roots to write whether or not they are serializable</param>
internal sealed record ShadowSerialization(bool Serializable, HashSet<ShadowRoot>? Explicit);

/// <summary>Writes a DOM tree back as HTML, so a document a script changed can be parsed again and give the same tree.</summary>
internal static class ScriptSerializer
{
    /// <summary>The document's mode as the DOCTYPE that gives it.</summary>
    public static string DocType(DocumentMode mode) => mode switch
    {
        DocumentMode.NoQuirks => "<!DOCTYPE html>",
        DocumentMode.LimitedQuirks => "<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0 Transitional//EN\" \"http://www.w3.org/TR/xhtml1/DTD/xhtml1-transitional.dtd\">",
        _ => string.Empty,
    };

    public static string SerializeChildren(Node node, ShadowSerialization? shadow = null) =>
        HtmlSerializer.SerializeChildren(node, Options(shadow, null, null));

    /// <summary>
    /// The children of <paramref name="node"/> as markup in which a media element that is playing somewhere is told where: its <c>src</c> (and that of its
    /// <c>source</c> children) gets a media fragment (<c>#t=seconds</c>) for the position <paramref name="positionOf"/> reports, so a copy of the document
    /// that has its own player shows the picture the live element shows.
    /// </summary>
    public static string SerializeChildren(Node node, Func<Element, TimeSpan?> positionOf) =>
        HtmlSerializer.SerializeChildren(node, Options(null, positionOf, null));

    /// <summary>
    /// The children of <paramref name="node"/> as markup in which a <c>canvas</c> that stands in for an OffscreenCanvas has the size <paramref name="sizeOf"/> reports, whatever its
    /// <c>width</c> and <c>height</c> attributes have come to say (a copy of the document lays it out at the size of its bitmap).
    /// </summary>
    public static string SerializeChildren(Node node, Func<Element, (double Width, double Height)?> sizeOf) =>
        HtmlSerializer.SerializeChildren(node, Options(null, null, sizeOf));

    /// <summary>Both: media elements told where their players are, and placeholder canvases given their size.</summary>
    public static string SerializeChildren(Node node, Func<Element, TimeSpan?> positionOf, Func<Element, (double Width, double Height)?> sizeOf) =>
        HtmlSerializer.SerializeChildren(node, Options(null, positionOf, sizeOf));

    public static string SerializeNode(Node node) => HtmlSerializer.SerializeNode(node);

    private static HtmlSerializeOptions Options(ShadowSerialization? shadow, Func<Element, TimeSpan?>? positionOf, Func<Element, (double Width, double Height)?>? sizeOf) =>
        new()
        {
            SerializableShadowRoots = shadow?.Serializable ?? false,
            ExplicitShadowRoots = shadow?.Explicit,
            PositionOf = positionOf,
            SizeOf = sizeOf,
        };
}
