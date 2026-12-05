using System;
using System.Collections.Generic;

namespace PeachBrackets.Cookies;

/// <summary>Whether a cookie is sent with requests that come from another site, as the Cookie Store API names it.</summary>
public enum CookieSameSite
{
    /// <summary>Never with a request from another site.</summary>
    Strict,

    /// <summary>With a top-level navigation from another site, not with its sub-requests.</summary>
    Lax,

    /// <summary>With every request.</summary>
    None,
}

/// <summary>A cookie as the Cookie Store API reports it (<c>CookieListItem</c>).</summary>
/// <param name="Name">the name</param>
/// <param name="Value">the value</param>
/// <param name="Domain">the domain it is for, or null when it is for the host that set it only</param>
/// <param name="Path">the path it is for</param>
/// <param name="Expires">when it expires, or null for a session cookie</param>
/// <param name="Secure">whether it is sent only over a secure connection</param>
/// <param name="SameSite">whether it goes with requests from other sites</param>
/// <param name="Partitioned">whether it is kept apart for the top-level site it was set under</param>
public sealed record CookieListItem(string Name, string Value, string? Domain, string Path, DateTimeOffset? Expires, bool Secure, CookieSameSite SameSite, bool Partitioned);

/// <summary>What <see cref="CookieStore.SetAsync(CookieInit)"/> is given (<c>CookieInit</c>).</summary>
public sealed class CookieInit
{
    /// <summary>The name.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The value.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>When it expires, or null for a session cookie.</summary>
    public DateTimeOffset? Expires { get; set; }

    /// <summary>The domain it is for, or null for the host of the store's address only.</summary>
    public string? Domain { get; set; }

    /// <summary>The path it is for; <c>/</c> by default.</summary>
    public string Path { get; set; } = "/";

    /// <summary>Whether it goes with requests from other sites; <see cref="CookieSameSite.Strict"/> by default.</summary>
    public CookieSameSite SameSite { get; set; } = CookieSameSite.Strict;

    /// <summary>Whether it is kept apart for the top-level site.</summary>
    public bool Partitioned { get; set; }
}

/// <summary>What <see cref="CookieStore.GetAsync(CookieStoreGetOptions)"/> and <see cref="CookieStore.GetAllAsync(CookieStoreGetOptions)"/> look for (<c>CookieStoreGetOptions</c>).</summary>
public sealed class CookieStoreGetOptions
{
    /// <summary>The name of the cookie, or null for any.</summary>
    public string? Name { get; set; }

    /// <summary>The address the cookies are for, or null for the store's own; it must be the store's address or one under its path.</summary>
    public Uri? Url { get; set; }
}

/// <summary>What <see cref="CookieStore.DeleteAsync(CookieStoreDeleteOptions)"/> removes (<c>CookieStoreDeleteOptions</c>).</summary>
public sealed class CookieStoreDeleteOptions
{
    /// <summary>The name of the cookie.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The domain it was set for, or null for a host-only cookie.</summary>
    public string? Domain { get; set; }

    /// <summary>The path it was set for; <c>/</c> by default.</summary>
    public string Path { get; set; } = "/";

    /// <summary>Whether it is a partitioned cookie.</summary>
    public bool Partitioned { get; set; }
}

/// <summary>The cookies a change set or removed (<c>CookieChangeEvent</c>).</summary>
public sealed class CookieChangeEventArgs : EventArgs
{
    internal CookieChangeEventArgs(IReadOnlyList<CookieListItem> changed, IReadOnlyList<CookieListItem> deleted)
    {
        Changed = changed;
        Deleted = deleted;
    }

    /// <summary>The cookies that were set, or whose value changed.</summary>
    public IReadOnlyList<CookieListItem> Changed { get; }

    /// <summary>The cookies that were removed or expired (with the value they had).</summary>
    public IReadOnlyList<CookieListItem> Deleted { get; }
}
