using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Security;

/// <summary>
/// The public suffixes the engine uses to tell what a <em>site</em> is (the registrable domain: one label more than a public suffix) and how far <c>document.domain</c> may be relaxed. The
/// rules are those of the public suffix list (<c>*.ck</c> wildcards and <c>!www.ck</c> exceptions included); the engine knows the country-code second levels and the hosting domains that
/// pages most often sit under, and a host that wants the complete list gives it to <see cref="Add"/>.
/// </summary>
public static class PublicSuffix
{
    private static readonly string[] s_builtIn =
    [
        // Country-code registries that sell names under a second level.
        "co.uk", "org.uk", "me.uk", "ltd.uk", "plc.uk", "net.uk", "ac.uk", "gov.uk", "sch.uk", "nhs.uk", "police.uk",
        "com.au", "net.au", "org.au", "edu.au", "gov.au", "asn.au", "id.au",
        "co.nz", "net.nz", "org.nz", "govt.nz", "ac.nz", "school.nz", "geek.nz",
        "co.jp", "ne.jp", "or.jp", "ac.jp", "go.jp", "ad.jp", "ed.jp", "gr.jp", "lg.jp",
        "co.kr", "or.kr", "ne.kr", "go.kr", "ac.kr", "re.kr",
        "com.cn", "net.cn", "org.cn", "gov.cn", "edu.cn", "ac.cn",
        "com.hk", "org.hk", "net.hk", "edu.hk", "gov.hk", "idv.hk",
        "com.tw", "org.tw", "net.tw", "edu.tw", "gov.tw", "idv.tw",
        "com.sg", "org.sg", "net.sg", "edu.sg", "gov.sg", "per.sg",
        "co.in", "net.in", "org.in", "ac.in", "edu.in", "gov.in", "res.in", "firm.in", "gen.in", "ind.in",
        "com.br", "net.br", "org.br", "gov.br", "edu.br", "art.br", "blog.br", "eco.br", "mil.br", "tv.br",
        "com.ar", "net.ar", "org.ar", "gob.ar", "edu.ar", "gov.ar", "int.ar", "mil.ar",
        "com.mx", "net.mx", "org.mx", "gob.mx", "edu.mx",
        "co.za", "net.za", "org.za", "gov.za", "ac.za", "edu.za", "web.za", "nom.za",
        "com.tr", "net.tr", "org.tr", "gov.tr", "edu.tr", "gen.tr", "web.tr", "bel.tr", "k12.tr", "av.tr", "dr.tr",
        "com.ru", "net.ru", "org.ru", "pp.ru", "msk.ru", "spb.ru",
        "co.il", "org.il", "net.il", "ac.il", "gov.il", "muni.il", "k12.il",
        "com.ua", "net.ua", "org.ua", "gov.ua", "edu.ua", "kiev.ua",
        "com.pl", "net.pl", "org.pl", "edu.pl", "gov.pl", "info.pl", "biz.pl",
        "com.es", "org.es", "nom.es", "gob.es", "edu.es",
        "co.id", "or.id", "web.id", "ac.id", "go.id", "my.id", "biz.id",
        "co.th", "in.th", "or.th", "ac.th", "go.th", "mi.th", "net.th",
        "com.my", "net.my", "org.my", "edu.my", "gov.my", "name.my",
        "com.ph", "net.ph", "org.ph", "edu.ph", "gov.ph",
        "com.vn", "net.vn", "org.vn", "edu.vn", "gov.vn",
        "com.eg", "org.eg", "net.eg", "edu.eg", "gov.eg",
        "com.sa", "net.sa", "org.sa", "edu.sa", "gov.sa",
        "co.ke", "or.ke", "ne.ke", "go.ke", "ac.ke",
        "com.ng", "org.ng", "net.ng", "edu.ng", "gov.ng",
        "com.co", "net.co", "org.co", "edu.co", "gov.co", "nom.co",
        "com.pe", "net.pe", "org.pe", "edu.pe", "gob.pe",
        "com.ve", "net.ve", "org.ve", "co.ve",
        "co.cr", "or.cr", "ac.cr", "go.cr",
        "com.pt", "org.pt", "edu.pt", "gov.pt",
        "co.at", "or.at", "ac.at", "gv.at",
        "com.gr", "net.gr", "org.gr", "edu.gr", "gov.gr",
        "co.ua", "co.ir", "ac.ir", "org.ir", "gov.ir",
        // Wildcard and exception rules, as the list writes them.
        "*.ck", "!www.ck", "*.er", "*.fk", "*.kh", "*.mm", "*.np", "*.pg", "*.bd",
        // Names that hosting services hand out to their customers.
        "github.io", "githubusercontent.com", "gitlab.io", "bitbucket.io", "herokuapp.com", "herokussl.com", "blogspot.com", "blogspot.co.uk", "appspot.com",
        "cloudfront.net", "azurewebsites.net", "azureedge.net", "cloudapp.net", "netlify.app", "vercel.app", "now.sh", "pages.dev", "workers.dev", "web.app", "firebaseapp.com",
        "s3.amazonaws.com", "elasticbeanstalk.com", "execute-api.us-east-1.amazonaws.com", "fly.dev", "onrender.com", "glitch.me", "repl.co", "surge.sh",
        "wordpress.com", "tumblr.com", "wixsite.com", "weebly.com", "myshopify.com", "000webhostapp.com", "ngrok.io", "ngrok-free.app", "trycloudflare.com",
        "dyndns.org", "no-ip.org", "duckdns.org", "myftp.org", "hopto.org", "ddns.net", "serveo.net", "localhost.run",
    ];

    private static volatile Rules s_rules = Rules.From(s_builtIn);

    private sealed class Rules
    {
        public required HashSet<string> Exact { get; init; }

        public required HashSet<string> Wildcards { get; init; }

        public required HashSet<string> Exceptions { get; init; }

        public static Rules From(IEnumerable<string> rules)
        {
            var exact = new HashSet<string>(StringComparer.Ordinal);
            var wildcards = new HashSet<string>(StringComparer.Ordinal);
            var exceptions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var raw in rules)
            {
                var rule = raw.Trim().ToLowerInvariant();
                if (rule.Length == 0 || rule.StartsWith("//", StringComparison.Ordinal))
                    continue;

                if (rule.StartsWith('!'))
                    exceptions.Add(rule[1..]);
                else if (rule.StartsWith("*.", StringComparison.Ordinal))
                    wildcards.Add(rule[2..]);
                else
                    exact.Add(rule);
            }

            return new Rules { Exact = exact, Wildcards = wildcards, Exceptions = exceptions };
        }
    }

    private static readonly object s_lock = new();

    private static string[] s_added = [];

    /// <summary>Adds rules to those the engine knows: a host that wants the complete public suffix list gives it all here.</summary>
    /// <param name="rules">the rules, one per entry, in the list's syntax (<c>co.uk</c>, <c>*.ck</c>, <c>!www.ck</c>); blank entries and <c>//</c> comments are ignored</param>
    /// <exception cref="ArgumentNullException"><paramref name="rules"/> is null</exception>
    public static void Add(IEnumerable<string> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        lock (s_lock)
        {
            s_added = [.. s_added, .. rules];
            s_rules = Rules.From(s_builtIn.Concat(s_added));
        }
    }

    /// <summary>Whether a host is a public suffix: a name nobody owns, under which others register (<c>com</c>, <c>co.uk</c>, <c>github.io</c>).</summary>
    /// <param name="host">the host name, in lower case or not</param>
    /// <returns>true when it is one; false for a name below one, an address, or an empty host</returns>
    public static bool IsPublicSuffix(string host) => SuffixLength(Labels(host)) is var length && length > 0 && length == Labels(host).Length;

    /// <summary>
    /// The registrable domain of a host (the public suffix and one label before it: <c>example.co.uk</c> for <c>a.b.example.co.uk</c>), which is what makes two hosts the same site.
    /// </summary>
    /// <param name="host">the host name</param>
    /// <returns>the registrable domain, the host itself for an address or a name with no dot, or null when the host is a public suffix</returns>
    public static string? RegistrableDomain(string host)
    {
        var labels = Labels(host);
        if (labels.Length == 0)
            return null;

        if (System.Net.IPAddress.TryParse(host.Trim('[', ']'), out _) || labels.Length == 1)
            return string.Join('.', labels);

        var suffix = SuffixLength(labels);
        if (suffix >= labels.Length)
            return null;

        return string.Join('.', labels.Skip(labels.Length - suffix - 1));
    }

    /// <summary>
    /// Whether a document of <paramref name="host"/> may set its <c>document.domain</c> to <paramref name="domain"/>: the domain is the host or a suffix of it made of whole labels, and is not
    /// itself a public suffix.
    /// </summary>
    /// <param name="host">the document's host</param>
    /// <param name="domain">the domain the page asks for</param>
    /// <returns>true when the relaxation is allowed</returns>
    public static bool MayRelaxTo(string host, string domain)
    {
        host = host.Trim().ToLowerInvariant();
        domain = domain.Trim().ToLowerInvariant();
        if (domain.Length == 0 || System.Net.IPAddress.TryParse(host.Trim('[', ']'), out _))
            return false;

        if (!(host == domain || host.EndsWith("." + domain, StringComparison.Ordinal)))
            return false;

        return host == domain || !IsPublicSuffix(domain);
    }

    private static string[] Labels(string host) =>
        string.IsNullOrWhiteSpace(host) ? [] : host.Trim().TrimEnd('.').ToLowerInvariant().Split('.', StringSplitOptions.RemoveEmptyEntries);

    // The number of labels of the public suffix at the end of the name: the longest rule that matches, an exception rule taking its own name minus one label, and one label (the top-level
    // domain) when no rule matches.
    private static int SuffixLength(string[] labels)
    {
        if (labels.Length == 0)
            return 0;

        var rules = s_rules;
        var best = 1;
        for (var take = 1; take <= labels.Length; take++)
        {
            var candidate = string.Join('.', labels.Skip(labels.Length - take));
            if (rules.Exceptions.Contains(candidate))
                return take - 1;

            if (rules.Exact.Contains(candidate))
                best = Math.Max(best, take);

            if (take > 1 && rules.Wildcards.Contains(string.Join('.', labels.Skip(labels.Length - take + 1))))
                best = Math.Max(best, take);
        }

        return best;
    }
}
