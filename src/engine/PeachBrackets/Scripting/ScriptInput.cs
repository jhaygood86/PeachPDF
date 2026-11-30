using System;

namespace PeachBrackets.ScriptHosting;

/// <summary>Input a user made on a screen, to be delivered to a document's scripts (<see cref="IScriptHost.DispatchInputAsync"/>).</summary>
/// <param name="Type">the event type: <c>click</c>, <c>mousedown</c>, <c>mouseup</c>, <c>keydown</c>, <c>keyup</c>, <c>focus</c>, <c>blur</c></param>
/// <param name="Key">for a key, its <c>key</c> value (<c>Enter</c>, <c>a</c>)</param>
/// <param name="Code">for a key, its <c>code</c> value</param>
/// <param name="KeyCode">for a key, the legacy <c>keyCode</c></param>
/// <param name="Button">for a pointer, the button (0 is the primary one)</param>
/// <param name="ClientX">for a pointer, where it was, in CSS pixels from the left of the viewport</param>
/// <param name="ClientY">for a pointer, where it was, in CSS pixels from the top of the viewport</param>
public sealed record ScriptInput(string Type, string? Key = null, string? Code = null, int KeyCode = 0, int Button = 0, double ClientX = 0, double ClientY = 0);

/// <summary>A navigation a script's document asks for: a click on a link nobody cancelled. The host (a view, a window manager) decides what to do with it.</summary>
/// <param name="Url">the address the link names, resolved against the document's base</param>
/// <param name="Target">the link's <c>target</c> (empty for the current context)</param>
/// <param name="Rel">the link's <c>rel</c> tokens</param>
/// <param name="Source">the link</param>
public sealed record ScriptNavigation(string Url, string Target, string Rel, PeachBrackets.Dom.Element Source);

/// <summary>What <see cref="HtmlDocument.DispatchScriptInputAsync"/> came to.</summary>
/// <param name="DefaultAllowed">false when a script cancelled the event: the host does not do what it would do for the input</param>
/// <param name="DocumentChanged">whether the scripts changed the document, which was then loaded and laid out again</param>
/// <param name="Navigations">the places the document asked to go (a click on a link nobody cancelled): the host decides what to do with them</param>
public readonly record struct ScriptInputResult(bool DefaultAllowed, bool DocumentChanged, System.Collections.Generic.IReadOnlyList<ScriptNavigation> Navigations);
