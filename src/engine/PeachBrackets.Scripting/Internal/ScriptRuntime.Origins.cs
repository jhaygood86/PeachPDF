using Jint.Native;
using Jint.Native.Object;
using PeachBrackets.Security;
using System;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

// document.domain, window.originAgentCluster and window.crossOriginIsolated: what a document says about the origin it shares.
internal sealed partial class ScriptRuntime
{
    // The Origin-Agent-Cluster header asks for an origin-keyed agent cluster (?1), in which document.domain cannot relax the origin.
    private bool OriginAgentCluster => Services.ResponseHeader("Origin-Agent-Cluster")?.Trim() == "?1";

    // Whether the window is cross-origin isolated: a top-level page whose opener policy is same-origin and that has an embedder policy, or a frame of one that has an embedder policy too.
    private bool CrossOriginIsolated => Services.EmbedderPolicy != EmbedderPolicy.UnsafeNone
        && (_framesParent is null ? Services.OpenerPolicy == OpenerPolicy.SameOrigin : _framesParent.CrossOriginIsolated);

    private void InstallOriginProperties(ObjectInstance global)
    {
        Js.Accessor(Engine, global, "originAgentCluster", _ => Js.Bool(OriginAgentCluster || CrossOriginIsolated));
        Js.Accessor(Engine, global, "crossOriginIsolated", _ => Js.Bool(CrossOriginIsolated));
    }

    // document.domain: the host, or what the document relaxed it to.
    private JsValue GetDocumentDomain(DomDocument document)
    {
        var origin = OriginOfDocument(document);
        if (origin is null)
            return Js.Str(ServicesOf(document).BaseUri is { IsAbsoluteUri: true, Scheme: "http" or "https" } address ? address.IdnHost : string.Empty);

        return Js.Str(origin.Domain ?? origin.Host ?? string.Empty);
    }

    // Setting it may only drop labels from the left of the host, down to a registrable domain (two labels), never to an address or a single label; an opaque origin and a document in an
    // origin-keyed agent cluster have nothing to relax.
    private void SetDocumentDomain(DomDocument document, string value)
    {
        var origin = OriginOfDocument(document);
        if (origin is null || origin.Opaque)
            throw DomError("SecurityError", "Failed to set the 'domain' property on 'Document': the document is in a sandboxed origin.");

        if (OriginAgentCluster || (ReferenceEquals(document, Document) && CrossOriginIsolated))
            return;

        var host = origin.Host;
        value = value.Trim().ToLowerInvariant();
        if (host is null || System.Net.IPAddress.TryParse(host, out _) || value.Length == 0
            || !(host == value || host.EndsWith("." + value, StringComparison.Ordinal)) || value.Split('.').Length < 2)
        {
            throw DomError("SecurityError", $"Failed to set the 'domain' property on 'Document': '{value}' is not a suffix of '{host}'.");
        }

        origin.Domain = value;
    }
}
