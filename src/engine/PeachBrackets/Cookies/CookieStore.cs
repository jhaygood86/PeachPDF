using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Cookies;

/// <summary>
/// The Cookie Store API (<c>cookieStore</c>) of an address, over a <see cref="CookieJar"/>: the cookies a document at that address may read, and the operations to change them.
/// The same API a script has, for a host that works with cookies from C#.
/// </summary>
public sealed class CookieStore
{
    private readonly CookieJar _jar;

    internal CookieStore(CookieJar jar, Uri url)
    {
        _jar = jar;
        Url = url;
    }

    /// <summary>The address the store is for.</summary>
    public Uri Url { get; }

    /// <summary>Raised when a cookie this store can see was set or removed (the <c>change</c> event).</summary>
    public event EventHandler<CookieChangeEventArgs>? Change
    {
        add
        {
            // The store listens to the jar only while something listens to the store, so one nobody listens to is not kept alive by the jar.
            if (_change is null)
                _jar.Changed += Forward;

            _change += value;
        }
        remove
        {
            _change -= value;
            if (_change is null)
                _jar.Changed -= Forward;
        }
    }

    private EventHandler<CookieChangeEventArgs>? _change;

    /// <summary>The cookie of a name that goes with the store's address (<c>cookieStore.get</c>).</summary>
    /// <param name="name">the name</param>
    /// <returns>the cookie, or null</returns>
    public ValueTask<CookieListItem?> GetAsync(string name) => GetAsync(new CookieStoreGetOptions { Name = name });

    /// <summary>The first cookie that matches the options (<c>cookieStore.get</c>).</summary>
    /// <param name="options">what to look for</param>
    /// <returns>the cookie, or null</returns>
    public async ValueTask<CookieListItem?> GetAsync(CookieStoreGetOptions options) => (await GetAllAsync(options)).FirstOrDefault();

    /// <summary>Every cookie that goes with the store's address (<c>cookieStore.getAll</c>).</summary>
    /// <param name="name">only the cookies of this name, or null for all</param>
    /// <returns>the cookies, longest path first</returns>
    public ValueTask<IReadOnlyList<CookieListItem>> GetAllAsync(string? name = null) => GetAllAsync(new CookieStoreGetOptions { Name = name });

    /// <summary>Every cookie that matches the options (<c>cookieStore.getAll</c>).</summary>
    /// <param name="options">what to look for</param>
    /// <returns>the cookies, longest path first</returns>
    public ValueTask<IReadOnlyList<CookieListItem>> GetAllAsync(CookieStoreGetOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var url = options.Url ?? Url;
        if (!AddressIsWithin(url))
            throw new ArgumentException("The url must be the store's address or one under it.", nameof(options));

        return ValueTask.FromResult(_jar.GetFor(url, options.Name));
    }

    /// <summary>Sets a cookie for the store's host, <c>/</c> and the strict same-site mode (<c>cookieStore.set(name, value)</c>).</summary>
    /// <param name="name">the name</param>
    /// <param name="value">the value</param>
    /// <returns>a task that completes when it is set</returns>
    public ValueTask SetAsync(string name, string value) => SetAsync(new CookieInit { Name = name, Value = value });

    /// <summary>Sets a cookie (<c>cookieStore.set</c>); the cookie is secure when the store's address is.</summary>
    /// <param name="cookie">the cookie</param>
    /// <returns>a task that completes when it is set</returns>
    public ValueTask SetAsync(CookieInit cookie)
    {
        ArgumentNullException.ThrowIfNull(cookie);
        if (cookie.Name.Length == 0 && cookie.Value.Length == 0)
            throw new ArgumentException("A cookie needs a name or a value.", nameof(cookie));

        if (cookie.Name.Contains('=') || cookie.Name.Contains(';') || cookie.Value.Contains(';'))
            throw new ArgumentException("The name or value has a character a cookie cannot have.", nameof(cookie));

        _jar.Set(Url, cookie);
        return ValueTask.CompletedTask;
    }

    /// <summary>Removes the cookie of a name for the store's host and <c>/</c> (<c>cookieStore.delete(name)</c>).</summary>
    /// <param name="name">the name</param>
    /// <returns>a task that completes when it is removed</returns>
    public ValueTask DeleteAsync(string name) => DeleteAsync(new CookieStoreDeleteOptions { Name = name });

    /// <summary>Removes a cookie (<c>cookieStore.delete</c>).</summary>
    /// <param name="options">which one</param>
    /// <returns>a task that completes when it is removed</returns>
    public ValueTask DeleteAsync(CookieStoreDeleteOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _jar.Delete(Url, options);
        return ValueTask.CompletedTask;
    }

    // An address may be asked for when it is the store's own or has the same host and a path under the store's.
    private bool AddressIsWithin(Uri url) =>
        string.Equals(url.Host, Url.Host, StringComparison.OrdinalIgnoreCase) && url.Scheme == Url.Scheme && url.Port == Url.Port
        && url.AbsolutePath.StartsWith(Url.AbsolutePath.Length > 1 && Url.AbsolutePath.LastIndexOf('/') > 0 ? Url.AbsolutePath[..Url.AbsolutePath.LastIndexOf('/')] : "/", StringComparison.Ordinal);

    // Only what this store could read is passed on: the cookies of its own address.
    private void Forward(object? sender, CookieChangeEventArgs args)
    {
        if (_change is not { } handler)
            return;

        var visible = new HashSet<(string, string)>(_jar.GetFor(Url, null).Select(c => (c.Name, c.Path)));
        var changed = args.Changed.Where(c => visible.Contains((c.Name, c.Path))).ToList();
        var deleted = args.Deleted.Where(c => PathCovers(c.Path)).ToList();
        if (changed.Count > 0 || deleted.Count > 0)
            handler(this, new CookieChangeEventArgs(changed, deleted));
    }

    private bool PathCovers(string cookiePath)
    {
        var path = Url.AbsolutePath.Length == 0 ? "/" : Url.AbsolutePath;
        return path == cookiePath || (path.StartsWith(cookiePath, StringComparison.Ordinal) && (cookiePath.EndsWith('/') || path[cookiePath.Length] == '/'));
    }
}
