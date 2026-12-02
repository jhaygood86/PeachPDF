using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;

namespace PeachBrackets.Scripting.Internal;

internal sealed partial class ScriptRuntime
{
    // document.cookie: the cookies a script of this page set, by document and name. A cookie lives until the run ends (its expiry only decides whether it was deleted), and
    // the attributes that restrict where it is sent (path, domain, secure) are not applied: the jar is only what the page's own scripts read back.
    private readonly Dictionary<object, Dictionary<string, string>> _cookies = [];

    private string ReadCookies(object document) =>
        _cookies.TryGetValue(document, out var jar) ? string.Join("; ", jar.Select(each => each.Key.Length == 0 ? each.Value : each.Key + "=" + each.Value)) : string.Empty;

    private void WriteCookie(object document, string text)
    {
        var parts = text.Split(';');
        var pair = parts[0];
        var equals = pair.IndexOf('=');
        var name = (equals < 0 ? string.Empty : pair[..equals]).Trim();
        var value = (equals < 0 ? pair : pair[(equals + 1)..]).Trim();
        if (name.Length == 0 && equals >= 0 && value.Length == 0)
            return;

        var expired = false;
        foreach (var attribute in parts.Skip(1))
        {
            var at = attribute.IndexOf('=');
            var key = (at < 0 ? attribute : attribute[..at]).Trim();
            var setting = at < 0 ? string.Empty : attribute[(at + 1)..].Trim();
            if (key.Equals("max-age", StringComparison.OrdinalIgnoreCase) && long.TryParse(setting, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds <= 0)
                expired = true;
            else if (key.Equals("expires", StringComparison.OrdinalIgnoreCase) && DateTimeOffset.TryParse(setting, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var when) && when <= DateTimeOffset.UtcNow)
                expired = true;
        }

        if (!_cookies.TryGetValue(document, out var jar))
            _cookies[document] = jar = new Dictionary<string, string>(StringComparer.Ordinal);

        if (expired)
            jar.Remove(name);
        else
            jar[name] = value;
    }
}
