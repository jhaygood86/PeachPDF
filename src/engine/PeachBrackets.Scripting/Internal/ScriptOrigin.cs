using System;

namespace PeachBrackets.Scripting.Internal;

/// <summary>
/// The origin of a document, as the HTML Standard defines it: a scheme, host and port, or an opaque one that is equal to nothing but itself (a sandboxed frame, an address that has no origin).
/// What decides whether a script may reach into another document or only post a message to it.
/// </summary>
internal sealed class ScriptOrigin
{
    private ScriptOrigin(string serialized, bool opaque)
    {
        Serialized = serialized;
        Opaque = opaque;
    }

    /// <summary>The origin written as a web page writes it (<c>https://example.com</c>), or <c>null</c> for an opaque one.</summary>
    public string Serialized { get; }

    /// <summary>Whether it is opaque.</summary>
    public bool Opaque { get; }

    /// <summary>A new opaque origin, which no other is the same as.</summary>
    public static ScriptOrigin CreateOpaque() => new("null", true);

    /// <summary>The origin of a page the host gave no address: one every document that inherits it shares, not an opaque one (a page of a test or a string has cookies and storage).</summary>
    public static ScriptOrigin Unaddressed() => new("about:unaddressed", false);

    /// <summary>The origin of an address: a tuple for http, https and file, an opaque one for any other scheme (about:, data:).</summary>
    public static ScriptOrigin Of(Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!address.IsAbsoluteUri)
            return CreateOpaque();

        switch (address.Scheme)
        {
            case "http":
            case "https":
                return new ScriptOrigin(address.GetLeftPart(UriPartial.Authority).ToLowerInvariant(), false);
            case "file":
                // A file has no real origin; those of one location are treated as one so a local page and the frames it loads can talk.
                return new ScriptOrigin("file://", false);
            default:
                return CreateOpaque();
        }
    }

    /// <summary>Whether two origins are the same origin: the very same opaque one, or equal tuples.</summary>
    public static bool Same(ScriptOrigin? a, ScriptOrigin? b) =>
        ReferenceEquals(a, b) || (a is { Opaque: false } && b is { Opaque: false } && string.Equals(a.Serialized, b.Serialized, StringComparison.Ordinal));
}
