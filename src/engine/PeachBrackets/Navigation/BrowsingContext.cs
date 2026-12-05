using PeachBrackets.Security;
using System;
using System.Collections.Generic;

namespace PeachBrackets.Navigation;

/// <summary>
/// A browsing context (HTML Standard): the top-level page, or an iframe nested in another. The tree of contexts is what the rules for <em>choosing a navigable</em> and
/// <em>allowed to navigate</em> work on, so a link, a form, a script or a host that wants to go somewhere asks the same questions in the same place: which context does the
/// name <c>_parent</c> or <c>docs</c> mean, and may this context take that one away. A context does not load anything itself: whoever owns the context (the page's script host, a view) sets
/// <see cref="Navigator"/>, and <see cref="Navigate"/> calls it once the rules allow the navigation.
/// </summary>
public sealed class BrowsingContext
{
    private readonly List<BrowsingContext> _children = [];

    /// <summary>Makes a top-level context.</summary>
    /// <param name="name">its name, which a <c>target</c> can use</param>
    public BrowsingContext(string name = "")
    {
        Name = name;
    }

    /// <summary>The name a <c>target</c> can use (the <c>name</c> of an iframe); empty for none.</summary>
    public string Name { get; set; }

    /// <summary>The context this one is nested in, or null for a top-level context.</summary>
    public BrowsingContext? Parent { get; private set; }

    /// <summary>The top-level context this one belongs to (itself when it is one).</summary>
    public BrowsingContext Top => Parent?.Top ?? this;

    /// <summary>Whether this is a top-level context.</summary>
    public bool IsTop => Parent is null;

    /// <summary>The contexts nested directly in this one, in the order they were made.</summary>
    public IReadOnlyList<BrowsingContext> Children => _children;

    /// <summary>The sandboxing flags of the document the context shows (<see cref="SandboxingFlags.None"/> for none).</summary>
    public SandboxingFlags Sandboxing { get; set; }

    /// <summary>The address of the document the context shows, or null for one that has none (blank, <c>srcdoc</c>).</summary>
    public Uri? Address { get; set; }

    /// <summary>
    /// What loads an address in this context. It is set by the owner of the context; <see cref="Navigate"/> calls it for an allowed navigation. A context with none cannot be navigated
    /// (<see cref="Navigate"/> answers <see cref="NavigationOutcome.NotNavigable"/>).
    /// </summary>
    public Action<Uri>? Navigator { get; set; }

    private readonly List<BrowsingContext> _auxiliaries = [];

    /// <summary>The context that opened this one with <see cref="OpenAuxiliary"/> (what <c>window.opener</c> is), or null for one that was not opened by another or was opened with no opener.</summary>
    public BrowsingContext? Opener { get; private set; }

    /// <summary>Whether this context was opened by <see cref="OpenAuxiliary"/>: a window beside the page, not a frame in it.</summary>
    public bool IsAuxiliary { get; private set; }

    /// <summary>Whether <see cref="Close"/> was called.</summary>
    public bool IsClosed { get; private set; }

    /// <summary>Anything its owner wants to find again from the context (the script runtime of the document shown in it, for instance); the engine does not look at it.</summary>
    public object? Owner { get; set; }

    /// <summary>The auxiliary contexts the page of this top-level context opened and that can still be found by name, in the order they were opened.</summary>
    public IReadOnlyList<BrowsingContext> Auxiliaries => Top._auxiliaries;

    /// <summary>Raised on a top-level context when it, or a context in it, opened an auxiliary context with <see cref="OpenAuxiliary"/>: the host shows a window and loads <see cref="Address"/> of the new context into it.</summary>
    public event Action<BrowsingContext>? AuxiliaryOpened;

    /// <summary>Whether something listens for <see cref="AuxiliaryOpened"/> on the top-level context of this one: the host shows the windows the page opens, so a link may open one itself.</summary>
    public bool HasAuxiliaryOpenedHandler => Top.AuxiliaryOpened is not null;

    /// <summary>Raised when <see cref="Close"/> closes this context: the host closes the window.</summary>
    public event Action<BrowsingContext>? Closing;

    /// <summary>
    /// Whether a document in this context may open a window: not when its sandbox does not allow popups (<c>allow-popups</c>).
    /// </summary>
    public bool MayOpenAuxiliary => (Sandboxing & SandboxingFlags.AuxiliaryNavigation) == 0;

    /// <summary>
    /// Opens a new top-level context beside this one (the standard's "create a new auxiliary browsing context", which <c>window.open</c> and <c>target=_blank</c> do). Unless
    /// <paramref name="noOpener"/> is set it can reach this one as <see cref="Opener"/> and be found by name from the contexts of this tree. It keeps this context's sandbox only
    /// when the sandbox does not allow <c>allow-popups-to-escape-sandbox</c>. <see cref="AuxiliaryOpened"/> is raised on the top-level context for the host.
    /// </summary>
    /// <param name="name">the name of the new context (empty for none)</param>
    /// <param name="address">the address to load in it, or null for a blank page</param>
    /// <param name="noOpener">whether the new context has no <see cref="Opener"/> and cannot be found by name (<c>noopener</c>, <c>noreferrer</c>)</param>
    /// <returns>the new context, or null when the sandbox does not allow it</returns>
    public BrowsingContext? OpenAuxiliary(string name = "", Uri? address = null, bool noOpener = false)
    {
        if (!MayOpenAuxiliary)
        {
            return null;
        }

        var inherited = (Sandboxing & SandboxingFlags.PropagatesToAuxiliaryBrowsingContexts) != 0 ? Sandboxing : SandboxingFlags.None;
        var opened = new BrowsingContext(name) { IsAuxiliary = true, Address = address, Sandboxing = inherited, Opener = noOpener ? null : this };
        if (!noOpener)
        {
            Top._auxiliaries.Add(opened);
        }

        Top.AuxiliaryOpened?.Invoke(opened);
        return opened;
    }

    /// <summary>
    /// Puts this auxiliary context in a browsing context group of its own, as a <c>Cross-Origin-Opener-Policy</c> mismatch does: it has no <see cref="Opener"/> any more, cannot be found by
    /// name from the page that opened it, and has no name.
    /// </summary>
    /// <returns>true when it was cut off; false for a context that is not auxiliary or has no opener</returns>
    public bool SeverOpener()
    {
        if (!IsAuxiliary || Opener is null)
        {
            return false;
        }

        Opener.Top._auxiliaries.Remove(this);
        Opener = null;
        Name = string.Empty;
        OpenerSevered = true;
        return true;
    }

    /// <summary>Whether <see cref="SeverOpener"/> cut this context off from the page that opened it (a window opened with <c>noopener</c> never had an opener, so it is not severed).</summary>
    public bool OpenerSevered { get; private set; }

    /// <summary>Closes the context (<c>window.close()</c>): marks it closed, tells the host through <see cref="Closing"/> and takes an auxiliary context out of the names. Only an auxiliary context can be closed.</summary>
    /// <returns>true when it was closed</returns>
    public bool Close()
    {
        if (!IsAuxiliary || IsClosed)
        {
            return false;
        }

        IsClosed = true;
        Opener?.Top._auxiliaries.Remove(this);
        Closing?.Invoke(this);
        return true;
    }

    /// <summary>True while <see cref="Navigator"/> runs for a navigation that replaces the current history entry rather than adding one.</summary>
    public bool Replacing { get; private set; }

    /// <summary>Makes a context nested in this one.</summary>
    /// <param name="name">its name</param>
    /// <param name="sandboxing">its sandboxing flags</param>
    /// <returns>the new context</returns>
    public BrowsingContext CreateChild(string name = "", SandboxingFlags sandboxing = SandboxingFlags.None)
    {
        var child = new BrowsingContext(name) { Parent = this, Sandboxing = sandboxing };
        _children.Add(child);
        return child;
    }

    /// <summary>Takes this context, and the ones in it, out of the tree (the iframe was removed). A top-level context is left as it is.</summary>
    public void Detach()
    {
        Parent?._children.Remove(this);
        Parent = null;
    }

    /// <summary>Whether this context is <paramref name="other"/> or lies inside it, at any depth.</summary>
    /// <param name="other">the context that may contain this one</param>
    /// <returns>true when it does</returns>
    public bool IsInside(BrowsingContext other)
    {
        for (var context = this; context is not null; context = context.Parent)
        {
            if (ReferenceEquals(context, other))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The rules for choosing a navigable: the empty name and <c>_self</c> are this context, <c>_parent</c> its parent (itself at the top), <c>_top</c> its top-level context, and any other
    /// name the first context of that name in this one's tree (its own subtree first, then the rest of the tree, in tree order).
    /// </summary>
    /// <param name="target">the <c>target</c> name</param>
    /// <returns>the context, or null when the name is <c>_blank</c>, another keyword, or one no context has (a host may open a new window)</returns>
    public BrowsingContext? ChooseNavigable(string? target)
    {
        target = target?.Trim() ?? string.Empty;
        if (target.Length == 0 || target.Equals("_self", StringComparison.OrdinalIgnoreCase))
        {
            return this;
        }

        if (target.Equals("_parent", StringComparison.OrdinalIgnoreCase))
        {
            return Parent ?? this;
        }

        if (target.Equals("_top", StringComparison.OrdinalIgnoreCase))
        {
            return Top;
        }

        if (target.StartsWith('_'))
        {
            return null;
        }

        return FindNamed(this, target) ?? FindNamed(Top, target) ?? Top._auxiliaries.Find(a => !a.IsClosed && string.Equals(a.Name, target, StringComparison.Ordinal));
    }

    private static BrowsingContext? FindNamed(BrowsingContext root, string name)
    {
        if (string.Equals(root.Name, name, StringComparison.Ordinal))
        {
            return root;
        }

        foreach (var child in root._children)
        {
            if (FindNamed(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>
    /// The rules for whether this context is allowed to navigate <paramref name="target"/>: a context that is not sandboxed may navigate any; a sandboxed one only itself and the contexts inside
    /// it, and the top-level context when its flags allow it (<c>allow-top-navigation</c>, or <c>allow-top-navigation-by-user-activation</c> with a user's activation).
    /// </summary>
    /// <param name="target">the context to be navigated</param>
    /// <param name="userActivated">whether the navigation follows a user's activation (a click)</param>
    /// <returns>true when it is allowed</returns>
    /// <exception cref="ArgumentNullException"><paramref name="target"/> is null</exception>
    public bool MayNavigate(BrowsingContext target, bool userActivated)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (Sandboxing == SandboxingFlags.None || target.IsInside(this))
        {
            return true;
        }

        return target.IsTop && !IsTop && Sandboxing.AllowsTopNavigation(userActivated);
    }

    /// <summary>
    /// The navigate algorithm's decision, for a navigation this context starts: <paramref name="target"/> is found with <see cref="ChooseNavigable"/>, the sandbox rules are applied
    /// (<see cref="MayNavigate"/>), and the target's <see cref="Navigator"/> is called with the address.
    /// </summary>
    /// <param name="target">the <c>target</c> name</param>
    /// <param name="address">the address to go to</param>
    /// <param name="userActivated">whether the navigation follows a user's activation</param>
    /// <param name="replace">whether the history entry is replaced rather than added (<c>location.replace</c>), which the navigator reads from <see cref="Replacing"/></param>
    /// <returns>what happened</returns>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is null</exception>
    public NavigationOutcome Navigate(string? target, Uri address, bool userActivated, bool replace = false)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (ChooseNavigable(target) is not { } chosen)
        {
            return NavigationOutcome.NoContext;
        }

        if (!MayNavigate(chosen, userActivated))
        {
            return NavigationOutcome.Blocked;
        }

        if (chosen.Navigator is not { } navigator)
        {
            return NavigationOutcome.NotNavigable;
        }

        chosen.Replacing = replace;
        try
        {
            navigator(address);
        }
        finally
        {
            chosen.Replacing = false;
        }

        return NavigationOutcome.Navigated;
    }
}

/// <summary>What the page asked for when it navigated itself (<see cref="HtmlDocument.NavigationRequested"/>).</summary>
/// <param name="Address">the address to go to</param>
/// <param name="Replace">whether the current history entry is replaced rather than added</param>
public sealed record NavigationRequest(Uri Address, bool Replace);

/// <summary>What <see cref="BrowsingContext.Navigate"/> did.</summary>
public enum NavigationOutcome
{
    /// <summary>The address was handed to the context's navigator.</summary>
    Navigated,

    /// <summary>The name chooses no context (<c>_blank</c>, an unknown name): the host decides, for instance by opening a new window.</summary>
    NoContext,

    /// <summary>The sandbox of the context that started the navigation does not allow it.</summary>
    Blocked,

    /// <summary>The context chosen has no navigator: its owner loads nothing for it (the top-level page, for a script host: the host loads it).</summary>
    NotNavigable,
}
