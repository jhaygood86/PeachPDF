using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Security;

/// <summary>The value of a <c>Cross-Origin-Embedder-Policy</c> header (HTML Standard, "embedder policy value").</summary>
public enum EmbedderPolicy
{
    /// <summary>No policy (<c>unsafe-none</c>): a document may embed what it likes.</summary>
    UnsafeNone,

    /// <summary>A cross-origin resource must opt in with <c>Cross-Origin-Resource-Policy</c> or CORS (<c>require-corp</c>).</summary>
    RequireCorp,

    /// <summary>A cross-origin resource is fetched without credentials unless it opts in (<c>credentialless</c>).</summary>
    Credentialless,
}

/// <summary>The value of a <c>Cross-Origin-Opener-Policy</c> header.</summary>
public enum OpenerPolicy
{
    /// <summary>The window may be reached from any window that opened it or that it opened (<c>unsafe-none</c>).</summary>
    UnsafeNone,

    /// <summary>The window is cut off from cross-origin openers, but may open popups they keep (<c>same-origin-allow-popups</c>).</summary>
    SameOriginAllowPopups,

    /// <summary>The window shares a browsing context group only with same-origin windows of the same policy (<c>same-origin</c>).</summary>
    SameOrigin,

    /// <summary>As <see cref="SameOrigin"/>, and no cross-origin window may open it (<c>noopener-allow-popups</c>).</summary>
    NoopenerAllowPopups,
}

/// <summary>
/// The cross-origin isolation policies of a document: <c>Cross-Origin-Embedder-Policy</c> (COEP), <c>Cross-Origin-Opener-Policy</c> (COOP) and <c>Cross-Origin-Resource-Policy</c> (CORP), read
/// from response headers, and the rules that apply them to what a document embeds. A host with no script host uses them as well as a page does.
/// </summary>
public static class CrossOriginPolicy
{
    /// <summary>The embedder policy a response sets (names are matched without regard to case; an unknown value means none).</summary>
    /// <param name="headers">the response headers, or null</param>
    /// <returns>the policy</returns>
    public static EmbedderPolicy EmbedderOf(IEnumerable<KeyValuePair<string, string[]>>? headers) => HeaderToken(headers, "Cross-Origin-Embedder-Policy") switch
    {
        "require-corp" => EmbedderPolicy.RequireCorp,
        "credentialless" => EmbedderPolicy.Credentialless,
        _ => EmbedderPolicy.UnsafeNone,
    };

    /// <summary>The opener policy a response sets (an unknown value means none).</summary>
    /// <param name="headers">the response headers, or null</param>
    /// <returns>the policy</returns>
    public static OpenerPolicy OpenerOf(IEnumerable<KeyValuePair<string, string[]>>? headers) => HeaderToken(headers, "Cross-Origin-Opener-Policy") switch
    {
        "same-origin" => OpenerPolicy.SameOrigin,
        "same-origin-allow-popups" => OpenerPolicy.SameOriginAllowPopups,
        "noopener-allow-popups" => OpenerPolicy.NoopenerAllowPopups,
        _ => OpenerPolicy.UnsafeNone,
    };

    /// <summary>
    /// Whether a document whose responses set these policies is cross-origin isolated: its opener policy is <c>same-origin</c> and its embedder policy is not <c>unsafe-none</c>.
    /// </summary>
    /// <param name="headers">the response headers of the document, or null</param>
    /// <returns>true when it is</returns>
    public static bool IsCrossOriginIsolated(IEnumerable<KeyValuePair<string, string[]>>? headers)
    {
        var list = headers?.ToList();
        return OpenerOf(list) == OpenerPolicy.SameOrigin && EmbedderOf(list) != EmbedderPolicy.UnsafeNone;
    }

    /// <summary>Whether a window opened by a document with opener policy <paramref name="opener"/> keeps a reference to that opener when it shows a page with opener policy <paramref name="opened"/>.</summary>
    /// <param name="opener">the opener policy of the opening document</param>
    /// <param name="openerAddress">the address of the opening document</param>
    /// <param name="opened">the opener policy of the page the new window shows</param>
    /// <param name="openedAddress">the address of that page</param>
    /// <returns>true when the two windows can reach each other</returns>
    public static bool KeepsOpener(OpenerPolicy opener, Uri openerAddress, OpenerPolicy opened, Uri openedAddress)
    {
        ArgumentNullException.ThrowIfNull(openerAddress);
        ArgumentNullException.ThrowIfNull(openedAddress);
        if (opened == OpenerPolicy.NoopenerAllowPopups)
            return false;

        var sameOrigin = SameOrigin(openerAddress, openedAddress);
        if (opener == OpenerPolicy.SameOrigin || opened == OpenerPolicy.SameOrigin)
            return opener == opened && sameOrigin;

        if (opener == OpenerPolicy.SameOriginAllowPopups)
            return opened == OpenerPolicy.UnsafeNone || (opened == OpenerPolicy.SameOriginAllowPopups && sameOrigin);

        return opened != OpenerPolicy.SameOriginAllowPopups || sameOrigin;
    }

    /// <summary>
    /// The cross-origin resource policy check for a request that is not made with CORS: a response of <c>same-origin</c> is for requests of its own origin, of <c>same-site</c> for requests of
    /// its own site, <c>cross-origin</c> for any; under an embedder policy of <c>require-corp</c> a cross-origin response that sets none is refused.
    /// </summary>
    /// <param name="requestor">the address of the document that makes the request</param>
    /// <param name="resource">the address the response was read from</param>
    /// <param name="responseHeaders">the response's headers</param>
    /// <param name="embedder">the embedder policy of the document that makes the request</param>
    /// <returns>false when the response may not be used there</returns>
    public static bool ResourceAllows(Uri requestor, Uri resource, IEnumerable<KeyValuePair<string, string[]>>? responseHeaders, EmbedderPolicy embedder)
    {
        ArgumentNullException.ThrowIfNull(requestor);
        ArgumentNullException.ThrowIfNull(resource);
        if (SameOrigin(requestor, resource))
            return true;

        return HeaderToken(responseHeaders, "Cross-Origin-Resource-Policy") switch
        {
            "same-origin" => false,
            "same-site" => SameSite(requestor, resource) && requestor.Scheme == resource.Scheme,
            "cross-origin" => true,
            // A header that says nothing a browser knows is no header.
            _ => embedder != EmbedderPolicy.RequireCorp,
        };
    }

    /// <summary>
    /// Whether a document with embedder policy <paramref name="embedder"/> may show a frame of <paramref name="frame"/>: a frame of another origin must pass the resource policy check, and its own
    /// response must set an embedder policy (so the isolation reaches down), unless the frame is <c>credentialless</c>.
    /// </summary>
    /// <param name="embedder">the embedder policy of the document that has the frame</param>
    /// <param name="embedderAddress">its address</param>
    /// <param name="frame">the address the frame's page was read from</param>
    /// <param name="frameHeaders">the response headers of the frame's page</param>
    /// <param name="credentialless">whether the iframe element has the <c>credentialless</c> attribute</param>
    /// <returns>false when the frame is not allowed</returns>
    public static bool FrameAllowed(EmbedderPolicy embedder, Uri embedderAddress, Uri frame, IEnumerable<KeyValuePair<string, string[]>>? frameHeaders, bool credentialless)
    {
        ArgumentNullException.ThrowIfNull(embedderAddress);
        ArgumentNullException.ThrowIfNull(frame);
        if (embedder == EmbedderPolicy.UnsafeNone || credentialless)
            return true;

        var list = frameHeaders?.ToList();
        return ResourceAllows(embedderAddress, frame, list, embedder) && EmbedderOf(list) != EmbedderPolicy.UnsafeNone;
    }

    private static bool SameOrigin(Uri a, Uri b) =>
        a.IsAbsoluteUri && b.IsAbsoluteUri && string.Equals(a.Scheme, b.Scheme, StringComparison.OrdinalIgnoreCase) && string.Equals(a.IdnHost, b.IdnHost, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port;

    // Same site: the registrable domain is the same. Without a public suffix list it is the last two labels of the host (three for a country-code suffix of two letters under a short second label), an address by its host.
    private static bool SameSite(Uri a, Uri b) => string.Equals(SiteOf(a), SiteOf(b), StringComparison.OrdinalIgnoreCase);

    private static string SiteOf(Uri address)
    {
        var host = address.IdnHost.ToLowerInvariant();
        if (System.Net.IPAddress.TryParse(host, out _) || !host.Contains('.'))
            return host;

        var labels = host.Split('.');
        var keep = labels.Length >= 3 && labels[^1].Length == 2 && labels[^2].Length <= 3 ? 3 : 2;
        return string.Join('.', labels.Skip(Math.Max(0, labels.Length - keep)));
    }

    // The first token of the named header (its value up to a ';' parameter), lowercased; null when it is not there.
    private static string? HeaderToken(IEnumerable<KeyValuePair<string, string[]>>? headers, string name)
    {
        var value = headers?.FirstOrDefault(h => h.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Value?.FirstOrDefault();
        return value?.Split(';')[0].Trim().Trim('"').ToLowerInvariant();
    }
}
