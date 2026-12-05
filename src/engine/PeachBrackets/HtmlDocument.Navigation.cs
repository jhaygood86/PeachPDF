using PeachBrackets.Navigation;
using System;
using System.Threading.Tasks;

namespace PeachBrackets;

public sealed partial class HtmlDocument
{
    /// <summary>
    /// Navigates the top-level context to <paramref name="address"/>: loads the page there and returns it as a new document that carries this document's <see cref="History"/> on (with an entry
    /// for the address, or this entry's address replaced when <paramref name="replace"/> is set). A change of the fragment alone keeps this document and adds the entry. The current document is not
    /// disposed: the host shows the new one and disposes the old.
    /// </summary>
    /// <param name="address">the address to go to</param>
    /// <param name="replace">whether to replace the current history entry rather than add one</param>
    /// <returns>the document to show: this one for a fragment change, a new one otherwise; null when the address could not be read (this document stays)</returns>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is null</exception>
    /// <exception cref="InvalidOperationException">the document was not loaded with a way to load another</exception>
    public async ValueTask<HtmlDocument?> NavigateAsync(Uri address, bool replace = false)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsAbsoluteUri && IsFragmentChange(History.Current.Address, address))
        {
            if (replace)
                History.ReplaceState(address);
            else
                History.PushState(address);

            return this;
        }

        return await LoadPageAsync(address, entry: replace ? NavigationEntry.Replace : NavigationEntry.Add);
    }

    /// <summary>
    /// Raised when the document asks to go to another page: a script set <c>location</c> or followed a link or form to the page itself (or a frame sent it to <c>_top</c>) and no host set the
    /// top-level context's <see cref="BrowsingContext.Navigator"/>. The host answers by calling <see cref="NavigateAsync"/> (later, not from inside the event) and showing what it returns.
    /// </summary>
    public event Action<NavigationRequest>? NavigationRequested
    {
        add
        {
            _navigationRequested += value;
            InstallNavigator();
        }
        remove
        {
            _navigationRequested -= value;
            if (_navigationRequested is null && _engineNavigator is not null && ReferenceEquals(BrowsingContext.Navigator, _engineNavigator))
            {
                BrowsingContext.Navigator = null;
                _engineNavigator = null;
            }
        }
    }

    private Action<NavigationRequest>? _navigationRequested;
    private Action<Uri>? _engineNavigator;

    // The top-level context's navigator, when the host did not give one and something listens: it raises NavigationRequested. Without a listener the page's navigations reach the host as before (ScriptInputResult.Navigations).
    private void InstallNavigator()
    {
        var context = BrowsingContext;
        if (context.Navigator is not null)
            return;

        _engineNavigator = address => _navigationRequested?.Invoke(new NavigationRequest(address, context.Replacing));
        context.Navigator = _engineNavigator;
    }

    /// <summary>Loads the current address again as a new document, keeping the history as it is.</summary>
    /// <returns>the new document, or null when the address could not be read</returns>
    /// <exception cref="InvalidOperationException">the document was not loaded with a way to load another</exception>
    public ValueTask<HtmlDocument?> ReloadAsync() => LoadPageAsync(History.Current.Address, NavigationEntry.Keep);

    /// <summary>
    /// Moves along the session history by <paramref name="delta"/> entries and shows the entry: the same document when only the fragment differs, otherwise the page of that entry loaded as a new
    /// document that shares the history.
    /// </summary>
    /// <param name="delta">how far: negative goes back</param>
    /// <returns>the document to show; null when there is no such entry or its page could not be read (the history is left where it was)</returns>
    /// <exception cref="InvalidOperationException">the document was not loaded with a way to load another</exception>
    public async ValueTask<HtmlDocument?> GoAsync(int delta)
    {
        var from = History.Current;
        if (History.Go(delta) is not { } entry)
            return null;

        if (IsFragmentChange(from.Address, entry.Address) || from.Address == entry.Address)
            return this;

        var page = await LoadPageAsync(entry.Address, NavigationEntry.Keep);
        if (page is null)
            History.Go(-delta);

        return page;
    }

    private static bool IsFragmentChange(Uri from, Uri to) =>
        string.Equals(from.GetLeftPart(UriPartial.Query), to.GetLeftPart(UriPartial.Query), StringComparison.Ordinal);

    private enum NavigationEntry
    {
        Add,
        Replace,
        Keep,
    }

    private async ValueTask<HtmlDocument?> LoadPageAsync(Uri address, NavigationEntry entry)
    {
        if (_options is null)
            throw new InvalidOperationException("The document has no options to load another page with.");

        var read = await ReadFrameHtmlAsync(address);
        if (read is null)
            return null;

        var reached = read.FinalAddress ?? address;
        switch (entry)
        {
            case NavigationEntry.Add:
                History.PushState(reached);
                break;
            case NavigationEntry.Replace:
                History.ReplaceState(reached);
                break;
        }

        // The history is the page's from the first script on, so what the page reads of it is what is true.
        var options = _options.CloneForNavigation(reached, read.Headers, History, BrowsingContext);
        // The page that comes asks for its own navigator, not this one's.
        if (_engineNavigator is not null && ReferenceEquals(BrowsingContext.Navigator, _engineNavigator))
            BrowsingContext.Navigator = null;

        // The page that was read replaces this one: its scripts are told they are being left before the new one starts.
        if (_container.ScriptHost is { } host && _container.LiveScriptDocument is { } live)
            host.DocumentUnloading(live);

        var page = await LoadWithOverridesAsync(read.Html, _renderContext, options, overridesFor: null);
        return page;
    }
}
