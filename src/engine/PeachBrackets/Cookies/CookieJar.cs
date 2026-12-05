using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace PeachBrackets.Cookies;

/// <summary>
/// The cookies of a browsing session: what <c>document.cookie</c> and <c>cookieStore</c> read and write in a script, and what a host puts on a request and takes from a response
/// without any script (<see cref="GetCookieHeader"/>, <see cref="StoreResponseCookies"/>). One jar is shared by a document and the frames inside it, which is how they share their
/// cookies; give the same one to <see cref="HtmlDocumentOptions.CookieJar"/> of several documents to share them across loads. Cookies are matched to an address the way RFC 6265 does
/// (domain, path, secure); the cookie store API of an address is <see cref="CreateStore"/>.
/// </summary>
public sealed class CookieJar
{
    private sealed class Entry
    {
        public required string Name { get; set; }

        public required string Value { get; set; }

        public required string Host { get; init; }

        public string? Domain { get; init; }

        public required string Path { get; init; }

        public DateTimeOffset? Expires { get; set; }

        public bool Secure { get; init; }

        public bool HttpOnly { get; init; }

        public CookieSameSite SameSite { get; init; }

        public bool Partitioned { get; init; }

        public long Created { get; set; }

        public CookieListItem ToItem() => new(Name, Value, Domain, Path, Expires, Secure, SameSite, Partitioned);
    }

    private readonly object _gate = new();
    private readonly List<Entry> _entries = [];
    private long _clock;

    /// <summary>Raised after cookies changed, with what was set and what was removed.</summary>
    public event EventHandler<CookieChangeEventArgs>? Changed;

    /// <summary>The cookie store of an address (a document's): the Cookie Store API over this jar.</summary>
    /// <param name="url">the address, whose host, path and scheme decide which cookies the store sees</param>
    /// <returns>the store</returns>
    public CookieStore CreateStore(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return new CookieStore(this, url);
    }

    /// <summary>Every cookie in the jar, whatever address it is for.</summary>
    /// <returns>the cookies, oldest first</returns>
    public IReadOnlyList<CookieListItem> GetAll()
    {
        lock (_gate)
        {
            Prune();
            return [.. _entries.OrderBy(e => e.Created).Select(e => e.ToItem())];
        }
    }

    /// <summary>Removes every cookie.</summary>
    public void Clear()
    {
        List<CookieListItem> removed;
        lock (_gate)
        {
            removed = [.. _entries.Select(e => e.ToItem())];
            _entries.Clear();
        }

        Raise([], removed);
    }

    /// <summary>The value of the <c>Cookie</c> header of a request to an address, or null when there is no cookie for it.</summary>
    /// <param name="url">the address requested</param>
    /// <returns>the header value (<c>a=1; b=2</c>)</returns>
    public string? GetCookieHeader(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var text = Read(url, includeHttpOnly: true, name: null);
        return text.Count == 0 ? null : string.Join("; ", text.Select(e => e.Name.Length == 0 ? e.Value : e.Name + "=" + e.Value));
    }

    /// <summary>Takes the cookies a response sets (its <c>Set-Cookie</c> headers); a cookie that is not for the address the response came from is refused.</summary>
    /// <param name="url">the address the response came from</param>
    /// <param name="setCookieHeaders">the values of its <c>Set-Cookie</c> headers</param>
    public void StoreResponseCookies(Uri url, IEnumerable<string> setCookieHeaders)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(setCookieHeaders);
        foreach (var header in setCookieHeaders)
            Write(url, header, fromScript: false);
    }

    /// <summary>What <c>document.cookie</c> reads at an address: the cookies a script may see (not the HTTP-only ones), as <c>a=1; b=2</c>.</summary>
    /// <param name="url">the document's address</param>
    /// <returns>the cookie string; empty when there is none</returns>
    public string GetDocumentCookie(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return string.Join("; ", Read(url, includeHttpOnly: false, name: null).Select(e => e.Name.Length == 0 ? e.Value : e.Name + "=" + e.Value));
    }

    /// <summary>What assigning to <c>document.cookie</c> does at an address: sets (or, when it has expired, removes) one cookie from a <c>Set-Cookie</c>-style string.</summary>
    /// <param name="url">the document's address</param>
    /// <param name="cookie">the string a script assigned</param>
    public void SetDocumentCookie(Uri url, string cookie)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(cookie);
        Write(url, cookie, fromScript: true);
    }

    internal IReadOnlyList<CookieListItem> GetFor(Uri url, string? name) => [.. Read(url, includeHttpOnly: false, name).Select(e => e.ToItem())];

    internal void Set(Uri url, CookieInit init)
    {
        var host = HostOf(url);
        var domain = init.Domain?.TrimStart('.').ToLowerInvariant();
        if (domain is not null && !DomainMatches(host, domain))
            throw new ArgumentException("The cookie's domain does not domain-match the store's address.", nameof(init));

        var path = string.IsNullOrEmpty(init.Path) ? "/" : init.Path;
        if (!path.StartsWith('/'))
            throw new ArgumentException("The cookie's path must start with '/'.", nameof(init));

        Store(url, new Entry
        {
            Name = init.Name,
            Value = init.Value,
            Host = host,
            Domain = domain,
            Path = path,
            Expires = init.Expires,
            Secure = url.Scheme == Uri.UriSchemeHttps,
            SameSite = init.SameSite,
            Partitioned = init.Partitioned,
        });
    }

    internal void Delete(Uri url, CookieStoreDeleteOptions options)
    {
        var host = HostOf(url);
        var domain = options.Domain?.TrimStart('.').ToLowerInvariant();
        var path = string.IsNullOrEmpty(options.Path) ? "/" : options.Path;
        Entry? removed = null;
        lock (_gate)
        {
            removed = _entries.FirstOrDefault(e => e.Name == options.Name && e.Path == path && e.Domain == domain && (domain is not null || e.Host == host) && e.Partitioned == options.Partitioned);
            if (removed is not null)
                _entries.Remove(removed);
        }

        if (removed is not null)
            Raise([], [removed.ToItem()]);
    }

    private static string HostOf(Uri url) => url.Host.ToLowerInvariant();

    private List<Entry> Read(Uri url, bool includeHttpOnly, string? name)
    {
        var host = HostOf(url);
        var secure = url.Scheme == Uri.UriSchemeHttps;
        var path = url.AbsolutePath.Length == 0 ? "/" : url.AbsolutePath;
        lock (_gate)
        {
            Prune();
            return [.. _entries
                .Where(e => (includeHttpOnly || !e.HttpOnly) && (!e.Secure || secure) && (name is null || e.Name == name)
                    && (e.Domain is null ? e.Host == host : DomainMatches(host, e.Domain)) && PathMatches(path, e.Path))
                .OrderByDescending(e => e.Path.Length).ThenBy(e => e.Created)];
        }
    }

    private void Write(Uri url, string text, bool fromScript)
    {
        var parts = text.Split(';');
        var pair = parts[0];
        var equals = pair.IndexOf('=');
        var name = (equals < 0 ? string.Empty : pair[..equals]).Trim();
        var value = (equals < 0 ? pair : pair[(equals + 1)..]).Trim();
        if (name.Length == 0 && value.Length == 0)
            return;

        var host = HostOf(url);
        string? domain = null;
        string? path = null;
        DateTimeOffset? expires = null;
        DateTimeOffset? maxAge = null;
        var secure = false;
        var httpOnly = false;
        var sameSite = CookieSameSite.Lax;
        var partitioned = false;
        foreach (var attribute in parts.Skip(1))
        {
            var at = attribute.IndexOf('=');
            var key = (at < 0 ? attribute : attribute[..at]).Trim().ToLowerInvariant();
            var setting = at < 0 ? string.Empty : attribute[(at + 1)..].Trim();
            switch (key)
            {
                case "domain" when setting.Length > 0:
                    domain = setting.TrimStart('.').ToLowerInvariant();
                    break;
                case "path" when setting.StartsWith('/'):
                    path = setting;
                    break;
                case "max-age" when long.TryParse(setting, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds):
                    maxAge = seconds <= 0 ? DateTimeOffset.MinValue : DateTimeOffset.UtcNow.AddSeconds(seconds);
                    break;
                case "expires" when DateTimeOffset.TryParse(setting, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when):
                    expires = when;
                    break;
                case "secure":
                    secure = true;
                    break;
                case "httponly":
                    httpOnly = true;
                    break;
                case "samesite":
                    sameSite = setting.ToLowerInvariant() switch { "strict" => CookieSameSite.Strict, "none" => CookieSameSite.None, _ => CookieSameSite.Lax };
                    break;
                case "partitioned":
                    partitioned = true;
                    break;
            }
        }

        // A script cannot set an HTTP-only cookie, and a cookie for another host's domain is refused.
        if (fromScript && httpOnly)
            return;

        if (domain is not null && !DomainMatches(host, domain))
            return;

        if (secure && url.Scheme != Uri.UriSchemeHttps)
            return;

        Store(url, new Entry
        {
            Name = name,
            Value = value,
            Host = host,
            Domain = domain,
            Path = path ?? DefaultPath(url),
            Expires = maxAge ?? expires,
            Secure = secure,
            HttpOnly = httpOnly,
            SameSite = sameSite,
            Partitioned = partitioned,
        });
    }

    private void Store(Uri url, Entry entry)
    {
        var changed = new List<CookieListItem>();
        var deleted = new List<CookieListItem>();
        lock (_gate)
        {
            var existing = _entries.FirstOrDefault(e => e.Name == entry.Name && e.Path == entry.Path && e.Domain == entry.Domain && (entry.Domain is not null || e.Host == entry.Host) && e.Partitioned == entry.Partitioned);
            if (entry.Expires is { } when && when <= DateTimeOffset.UtcNow)
            {
                if (existing is not null)
                {
                    _entries.Remove(existing);
                    deleted.Add(existing.ToItem());
                }
            }
            else if (existing is not null)
            {
                existing.Value = entry.Value;
                existing.Expires = entry.Expires;
                changed.Add(existing.ToItem());
            }
            else
            {
                entry.Created = ++_clock;
                _entries.Add(entry);
                changed.Add(entry.ToItem());
            }
        }

        if (changed.Count > 0 || deleted.Count > 0)
            Raise(changed, deleted);
    }

    // Removes the cookies that have expired (the caller holds the lock); a removed one is reported afterwards, outside it.
    private void Prune()
    {
        var now = DateTimeOffset.UtcNow;
        var expired = _entries.Where(e => e.Expires is { } when && when <= now).ToList();
        if (expired.Count == 0)
            return;

        foreach (var entry in expired)
            _entries.Remove(entry);

        var items = expired.Select(e => e.ToItem()).ToList();
        System.Threading.ThreadPool.QueueUserWorkItem(_ => Raise([], items));
    }

    private void Raise(IReadOnlyList<CookieListItem> changed, IReadOnlyList<CookieListItem> deleted) => Changed?.Invoke(this, new CookieChangeEventArgs(changed, deleted));

    // RFC 6265, 5.1.3.
    private static bool DomainMatches(string host, string domain) =>
        host == domain || (host.EndsWith("." + domain, StringComparison.Ordinal) && !System.Net.IPAddress.TryParse(host, out _));

    // RFC 6265, 5.1.4.
    private static bool PathMatches(string requestPath, string cookiePath) =>
        requestPath == cookiePath || (requestPath.StartsWith(cookiePath, StringComparison.Ordinal) && (cookiePath.EndsWith('/') || requestPath[cookiePath.Length] == '/'));

    // RFC 6265, 5.1.4: the directory of the address's path.
    private static string DefaultPath(Uri url)
    {
        var path = url.AbsolutePath;
        var last = path.LastIndexOf('/');
        return last <= 0 ? "/" : path[..last];
    }
}
