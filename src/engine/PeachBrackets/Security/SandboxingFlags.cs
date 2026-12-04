using System;
using System.Collections.Generic;

namespace PeachBrackets.Security;

/// <summary>
/// The sandboxing flags of the HTML Standard ("sandboxing flag set"): each member that is set is something the sandboxed document may <em>not</em> do. A document with
/// no sandbox has none set; <see cref="Sandboxing.Parse"/> sets all of them and clears the ones the <c>allow-*</c> keywords of the attribute allow.
/// </summary>
[Flags]
public enum SandboxingFlags
{
    /// <summary>No restriction.</summary>
    None = 0,

    /// <summary>Navigating other browsing contexts than its own descendants (sandboxed navigation browsing context flag).</summary>
    Navigation = 1 << 0,

    /// <summary>Creating auxiliary browsing contexts (<c>allow-popups</c>).</summary>
    AuxiliaryNavigation = 1 << 1,

    /// <summary>Navigating the top-level browsing context without a user's activation (<c>allow-top-navigation</c>).</summary>
    TopLevelNavigation = 1 << 2,

    /// <summary>Navigating the top-level browsing context with a user's activation (<c>allow-top-navigation-by-user-activation</c>).</summary>
    TopLevelNavigationWithUserActivation = 1 << 3,

    /// <summary>Navigating the top-level browsing context to a custom protocol (<c>allow-top-navigation-to-custom-protocols</c>).</summary>
    TopLevelNavigationToCustomProtocols = 1 << 4,

    /// <summary>Plugins (<c>embed</c> and <c>object</c> content).</summary>
    Plugins = 1 << 5,

    /// <summary>Keeping its own origin (<c>allow-same-origin</c>): when set, the document's origin is opaque.</summary>
    Origin = 1 << 6,

    /// <summary>Submitting forms (<c>allow-forms</c>).</summary>
    Forms = 1 << 7,

    /// <summary>Pointer lock (<c>allow-pointer-lock</c>).</summary>
    PointerLock = 1 << 8,

    /// <summary>Running scripts (<c>allow-scripts</c>).</summary>
    Scripts = 1 << 9,

    /// <summary>Features that trigger without the user asking (<c>allow-scripts</c> lifts it too).</summary>
    AutomaticFeatures = 1 << 10,

    /// <summary>Setting <c>document.domain</c>.</summary>
    DocumentDomain = 1 << 11,

    /// <summary><c>alert</c>, <c>confirm</c>, <c>prompt</c> and <c>print</c> (<c>allow-modals</c>).</summary>
    Modals = 1 << 12,

    /// <summary>Locking the screen orientation (<c>allow-orientation-lock</c>).</summary>
    OrientationLock = 1 << 13,

    /// <summary>The presentation API (<c>allow-presentation</c>).</summary>
    PresentationController = 1 << 14,

    /// <summary>Downloads (<c>allow-downloads</c>).</summary>
    Downloads = 1 << 15,

    /// <summary>Popups opened by the document keep the sandbox (<c>allow-popups-to-escape-sandbox</c> lifts it).</summary>
    PropagatesToAuxiliaryBrowsingContexts = 1 << 16,

    /// <summary>Every flag, as a <c>sandbox</c> attribute with no keywords sets.</summary>
    All = (1 << 17) - 1,
}

/// <summary>Parsing the <c>sandbox</c> attribute of an <c>iframe</c> and the <c>sandbox</c> directive of a Content Security Policy.</summary>
public static class Sandboxing
{
    private static readonly char[] Whitespace = [' ', '\t', '\n', '\r', '\f'];

    /// <summary>
    /// The flags a <c>sandbox</c> attribute (or directive) value sets: all of them, less what its keywords allow. Keywords are matched without regard to case and unknown ones are ignored.
    /// </summary>
    /// <param name="value">the attribute's value, or null when there is no attribute (no sandbox: <see cref="SandboxingFlags.None"/>)</param>
    /// <returns>the flags that are set</returns>
    public static SandboxingFlags Parse(string? value)
    {
        if (value is null)
            return SandboxingFlags.None;

        var flags = SandboxingFlags.All;
        foreach (var keyword in value.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries))
        {
            switch (keyword.ToLowerInvariant())
            {
                case "allow-same-origin": flags &= ~SandboxingFlags.Origin; break;
                case "allow-top-navigation": flags &= ~(SandboxingFlags.TopLevelNavigation | SandboxingFlags.TopLevelNavigationWithUserActivation); break;
                case "allow-top-navigation-by-user-activation": flags &= ~SandboxingFlags.TopLevelNavigationWithUserActivation; break;
                case "allow-top-navigation-to-custom-protocols": flags &= ~SandboxingFlags.TopLevelNavigationToCustomProtocols; break;
                case "allow-forms": flags &= ~SandboxingFlags.Forms; break;
                case "allow-pointer-lock": flags &= ~SandboxingFlags.PointerLock; break;
                case "allow-popups": flags &= ~SandboxingFlags.AuxiliaryNavigation; break;
                case "allow-popups-to-escape-sandbox": flags &= ~SandboxingFlags.PropagatesToAuxiliaryBrowsingContexts; break;
                case "allow-scripts": flags &= ~(SandboxingFlags.Scripts | SandboxingFlags.AutomaticFeatures); break;
                case "allow-modals": flags &= ~SandboxingFlags.Modals; break;
                case "allow-orientation-lock": flags &= ~SandboxingFlags.OrientationLock; break;
                case "allow-presentation": flags &= ~SandboxingFlags.PresentationController; break;
                case "allow-downloads": flags &= ~SandboxingFlags.Downloads; break;
            }
        }

        // The flags a keyword never lifts stay set in a sandbox: plugins, document.domain, and the navigation of the sandboxed document's own context tree.
        return flags;
    }

    /// <summary>Whether a document with these flags may run scripts.</summary>
    public static bool AllowsScripts(this SandboxingFlags flags) => (flags & SandboxingFlags.Scripts) == 0;

    /// <summary>Whether a document with these flags keeps the origin it was served from.</summary>
    public static bool KeepsOrigin(this SandboxingFlags flags) => (flags & SandboxingFlags.Origin) == 0;

    /// <summary>Whether a document with these flags may navigate the top-level browsing context.</summary>
    /// <param name="flags">the document's flags</param>
    /// <param name="userActivated">whether the navigation follows a user's activation (a click), which <c>allow-top-navigation-by-user-activation</c> permits</param>
    /// <returns>true when the navigation is allowed</returns>
    public static bool AllowsTopNavigation(this SandboxingFlags flags, bool userActivated) =>
        (flags & SandboxingFlags.TopLevelNavigation) == 0 || (userActivated && (flags & SandboxingFlags.TopLevelNavigationWithUserActivation) == 0);

    /// <summary>The names of the flags that are set, for a host's diagnostics.</summary>
    public static IReadOnlyList<string> Names(this SandboxingFlags flags)
    {
        var names = new List<string>();
        foreach (var value in Enum.GetValues<SandboxingFlags>())
        {
            if (value is SandboxingFlags.None or SandboxingFlags.All)
                continue;

            if ((flags & value) == value)
                names.Add(value.ToString());
        }

        return names;
    }
}
