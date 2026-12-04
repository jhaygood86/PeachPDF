using System;

namespace PeachBrackets.Security;

/// <summary>The referrer policies of the Referrer Policy standard.</summary>
public enum ReferrerPolicy
{
    /// <summary>No policy was given: the default, <see cref="StrictOriginWhenCrossOrigin"/>.</summary>
    Default = 0,

    /// <summary><c>no-referrer</c>: no <c>Referer</c> header.</summary>
    NoReferrer,

    /// <summary><c>no-referrer-when-downgrade</c>.</summary>
    NoReferrerWhenDowngrade,

    /// <summary><c>same-origin</c>.</summary>
    SameOrigin,

    /// <summary><c>origin</c>.</summary>
    Origin,

    /// <summary><c>strict-origin</c>.</summary>
    StrictOrigin,

    /// <summary><c>origin-when-cross-origin</c>.</summary>
    OriginWhenCrossOrigin,

    /// <summary><c>strict-origin-when-cross-origin</c>.</summary>
    StrictOriginWhenCrossOrigin,

    /// <summary><c>unsafe-url</c>.</summary>
    UnsafeUrl,
}

/// <summary>Reading a referrer policy and working out the referrer a request carries.</summary>
public static class Referrers
{
    /// <summary>The policy a header or attribute value names: the last token of a comma-separated list that is a policy, or null when none is (an unknown value changes nothing).</summary>
    public static ReferrerPolicy? Parse(string? value)
    {
        if (value is null)
            return null;

        ReferrerPolicy? found = null;
        foreach (var token in value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var policy = token.ToLowerInvariant() switch
            {
                "no-referrer" => ReferrerPolicy.NoReferrer,
                "no-referrer-when-downgrade" => ReferrerPolicy.NoReferrerWhenDowngrade,
                "same-origin" => ReferrerPolicy.SameOrigin,
                "origin" => ReferrerPolicy.Origin,
                "strict-origin" => ReferrerPolicy.StrictOrigin,
                "origin-when-cross-origin" => ReferrerPolicy.OriginWhenCrossOrigin,
                "strict-origin-when-cross-origin" => ReferrerPolicy.StrictOriginWhenCrossOrigin,
                "unsafe-url" => ReferrerPolicy.UnsafeUrl,
                _ => (ReferrerPolicy?)null,
            };

            if (policy is not null)
                found = policy;
        }

        return found;
    }

    /// <summary>
    /// The address a request from <paramref name="from"/> to <paramref name="to"/> sends as its referrer under <paramref name="policy"/>: the full address without its credentials and fragment, only its origin,
    /// or null for none. A document that is not at a network address (<c>about:</c>, <c>data:</c>, <c>blob:</c>) has none to send, and an address longer than 4096 characters is cut to its origin.
    /// </summary>
    /// <param name="policy">the policy in force</param>
    /// <param name="from">the address of the document making the request</param>
    /// <param name="to">where the request goes</param>
    /// <returns>the referrer, or null</returns>
    public static Uri? ReferrerFor(ReferrerPolicy policy, Uri? from, Uri to)
    {
        ArgumentNullException.ThrowIfNull(to);
        if (from is not { IsAbsoluteUri: true } || from.Scheme is "about" or "data" or "blob" or "javascript")
            return null;

        var full = new UriBuilder(from) { UserName = string.Empty, Password = string.Empty, Fragment = string.Empty }.Uri;
        var origin = new Uri(from.GetLeftPart(UriPartial.Authority) + "/");
        if (full.AbsoluteUri.Length > 4096)
            full = origin;

        var sameOrigin = from.Scheme == to.Scheme && from.IdnHost.Equals(to.IdnHost, StringComparison.OrdinalIgnoreCase) && from.Port == to.Port;
        var downgrade = IsTrustworthy(from) && !IsTrustworthy(to);
        return (policy == ReferrerPolicy.Default ? ReferrerPolicy.StrictOriginWhenCrossOrigin : policy) switch
        {
            ReferrerPolicy.NoReferrer => null,
            ReferrerPolicy.NoReferrerWhenDowngrade => downgrade ? null : full,
            ReferrerPolicy.SameOrigin => sameOrigin ? full : null,
            ReferrerPolicy.Origin => origin,
            ReferrerPolicy.StrictOrigin => downgrade ? null : origin,
            ReferrerPolicy.OriginWhenCrossOrigin => sameOrigin ? full : origin,
            ReferrerPolicy.UnsafeUrl => full,
            _ => sameOrigin ? full : downgrade ? null : origin,
        };
    }

    // Whether an address is one the standard calls potentially trustworthy: a secure scheme, a file, or the local machine.
    private static bool IsTrustworthy(Uri address) =>
        address.Scheme is "https" or "wss" or "file" || address.IdnHost is "localhost" or "::1" or "[::1]" || address.IdnHost.StartsWith("127.", StringComparison.Ordinal) && System.Net.IPAddress.TryParse(address.IdnHost, out _) || address.IdnHost.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
}
