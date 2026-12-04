using Jint.Native;
using Jint.Native.Object;
using PeachBrackets.Dom;
using PeachBrackets.Security;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PeachBrackets.Scripting.Internal;

/// <summary>The permissions policy of a document, as <c>document.permissionsPolicy</c> shows it (the engine owns the rules: <see cref="PermissionsPolicy"/>).</summary>
internal sealed partial class ScriptRuntime
{
    // The policy of each frame's document, made by the page that holds the frame; shared by every runtime so a nested frame reaches its embedder's.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DomDocument, PermissionsPolicy> s_permissions = new();

    // The features a policy can name that the standard lists, so features() has them though no header mentions them.
    private static readonly string[] StandardFeatures =
    [
        "accelerometer", "autoplay", "camera", "clipboard-read", "clipboard-write", "display-capture", "encrypted-media", "fullscreen", "geolocation", "gyroscope",
        "magnetometer", "microphone", "midi", "payment", "picture-in-picture", "publickey-credentials-get", "screen-wake-lock", "sync-xhr", "usb", "web-share", "xr-spatial-tracking",
    ];

    private PermissionsPolicy PermissionsOf(DomDocument document)
    {
        if (s_permissions.TryGetValue(document, out var known))
            return known;

        var services = ServicesOf(document);
        return s_permissions.GetValue(document, _ => PermissionsPolicy.ForTopLevel(services.SelfAddress, services.ResponseHeader("Permissions-Policy")));
    }

    private JsValue PermissionsPolicyObject(DomDocument document)
    {
        var policy = PermissionsOf(document);
        var result = new JsObject(Engine);
        Js.Method(Engine, result, "allowsFeature", 1, (_, args) =>
        {
            var feature = Js.AsText(Js.Arg(args, 0));
            if (!Js.IsNullish(Js.Arg(args, 1)))
                return Uri.TryCreate(Js.AsText(Js.Arg(args, 1)), UriKind.Absolute, out var origin) ? policy.IsAllowedFor(feature, origin) : false;

            return policy.IsAllowed(feature);
        });
        Js.Method(Engine, result, "features", 0, (_, _) => Js.Array(Engine, [.. StandardFeatures.Concat(policy.Features).Distinct().Select(Js.Str)]));
        Js.Method(Engine, result, "allowedFeatures", 0, (_, _) => Js.Array(Engine, [.. StandardFeatures.Concat(policy.Features).Distinct().Where(policy.IsAllowed).Select(Js.Str)]));
        Js.Method(Engine, result, "getAllowlistForFeature", 1, (_, args) =>
            Js.Array(Engine, policy.IsAllowed(Js.AsText(Js.Arg(args, 0))) ? [Js.Str(ServicesOf(document).SelfAddress.GetLeftPart(UriPartial.Authority))] : []));
        return result;
    }
}
