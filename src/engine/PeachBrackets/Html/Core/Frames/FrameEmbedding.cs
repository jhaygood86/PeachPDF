using System;
using System.Collections.Generic;
using System.Linq;
using PeachBrackets.Security;

namespace PeachBrackets.Html.Frames;

/// <summary>
/// Whether a response may be shown inside a frame of the pages around it: the <c>X-Frame-Options</c> header (RFC 7034) and the <c>frame-ancestors</c> directive of the
/// <c>Content-Security-Policy</c> header (CSP Level 3, "frame-ancestors"). When a policy carries <c>frame-ancestors</c> the <c>X-Frame-Options</c> header is not consulted.
/// </summary>
internal static class FrameEmbedding
{
    /// <summary>The origin an address has, as <c>scheme://host:port</c> with the default port made explicit; an address with no origin (<c>data:</c>, <c>about:</c>) has none.</summary>
    internal static string? OriginOf(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme is not ("http" or "https" or "ftp" or "ws" or "wss" or "file"))
            return null;

        return address.Scheme == "file" ? "file://" : $"{address.Scheme}://{address.IdnHost}:{address.Port}";
    }

    /// <summary>The origins of a list of ancestor addresses, innermost last; an ancestor with no origin is represented by null (it matches nothing).</summary>
    internal static IReadOnlyList<string?> OriginsOf(IEnumerable<string> ancestorAddresses) =>
        [.. ancestorAddresses.Select(a => Uri.TryCreate(a, UriKind.Absolute, out var uri) ? OriginOf(uri) : null)];

    /// <summary>
    /// Whether the response for <paramref name="frameAddress"/> may be framed.
    /// </summary>
    /// <param name="frameAddress">the address the framed document was read from</param>
    /// <param name="headers">the response headers (names are matched without regard to case)</param>
    /// <param name="ancestorOrigins">the origins of every document the frame is inside, as <see cref="OriginOf"/> gives them (null for one without an origin)</param>
    internal static bool Allows(Uri frameAddress, IEnumerable<KeyValuePair<string, string[]>>? headers, IReadOnlyList<string?> ancestorOrigins)
    {
        if (headers is null)
            return true;

        var all = headers.ToList();
        var policies = ContentSecurityPolicyList.Parse(all);
        var ancestors = ancestorOrigins.Select(o => o is null ? null : Uri.TryCreate(o == "file://" ? "file:///" : o, UriKind.Absolute, out var uri) ? uri : null).ToList();
        if (!policies.AllowsFrameAncestors(frameAddress, ancestors))
            return false;

        if (policies.HasFrameAncestors)
            return true;

        var options = all.Where(h => h.Key.Equals("X-Frame-Options", StringComparison.OrdinalIgnoreCase)).SelectMany(h => h.Value)
            .SelectMany(v => v.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).Select(v => v.ToLowerInvariant()).ToList();
        if (options.Count == 0)
            return true;

        // Several values that disagree are not a value a page may rely on: they block, as a browser blocks them.
        if (options.Distinct().Count() > 1)
            return false;

        switch (options[0])
        {
            case "deny":
                return false;
            case "sameorigin":
                var own = OriginOf(frameAddress);
                return own is not null && ancestorOrigins.All(ancestor => ancestor == own);
            default:
                // ALLOW-FROM was withdrawn and an unknown value means nothing: neither blocks.
                return true;
        }
    }
}
