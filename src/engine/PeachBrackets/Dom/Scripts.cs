using System;
using System.Linq;
using System.Threading.Tasks;

namespace PeachBrackets.Dom;

/// <summary>
/// What a host does for the HTML standard's script processing model: the document decides which <c>script</c> elements run, in what order and when they have run, and it fires their <c>load</c> and <c>error</c>
/// events; the host says whether it can run a script's language, fetches an external script's text and runs the code (the standard's "run a classic script").
/// </summary>
public interface IScriptExecutor
{
    /// <summary>Whether the host runs <c>type="module"</c> scripts.</summary>
    bool RunsModules { get; }

    /// <summary>Whether the host fetches and runs external scripts (those with a <c>src</c>); when it does not they are skipped, and count as started.</summary>
    bool LoadsExternalScripts { get; }

    /// <summary>Fetches the text of an external script.</summary>
    /// <param name="address">the <c>src</c> as written</param>
    /// <returns>the text, or null when it cannot be fetched</returns>
    ValueTask<string?> LoadAsync(string address);

    /// <summary>Runs the code of a script. While it runs <see cref="Document.CurrentScript"/> is the element (for a classic script).</summary>
    /// <param name="script">the <c>script</c> element</param>
    /// <param name="code">the code</param>
    /// <param name="source">where it came from: the address of an external script, or <c>inline</c></param>
    void Execute(Element script, string code, string source);

    /// <summary>Told that an external script could not be fetched, before the element gets its <c>error</c> event.</summary>
    /// <param name="script">the <c>script</c> element</param>
    /// <param name="address">the <c>src</c></param>
    void LoadFailed(Element script, string address)
    {
    }

    /// <summary>Whether a policy lets the script run: asked before an external script is fetched (<paramref name="address"/> is its <c>src</c>) and before an inline one runs (<paramref name="address"/> is null).</summary>
    /// <param name="script">the <c>script</c> element</param>
    /// <param name="address">the <c>src</c> as written, or null for an inline script</param>
    /// <param name="code">the text of an inline script, or null</param>
    /// <returns>false to skip the script (an external one gets an <c>error</c> event)</returns>
    bool MayRun(Element script, string? address, string? code) => true;
}

public sealed partial class Document
{
    /// <summary>Runs the scripts of the document for the host (see <see cref="RunScriptsAsync"/>); null when the document runs none.</summary>
    public IScriptExecutor? ScriptExecutor { get; set; }

    /// <summary>The standard's <c>currentScript</c>: the classic <c>script</c> element that is running, or null.</summary>
    public Element? CurrentScript { get; private set; }

    /// <summary>
    /// Runs the document's scripts as the HTML standard orders them: the scripts that are not deferred in tree order, then the deferred ones (an external script with <c>defer</c> or <c>async</c>). One a script adds
    /// is found by looking again each time. Each script is started once (<see cref="Element.ScriptAlreadyStarted"/>), an external one gets <c>load</c> when it has run and <c>error</c> when it could not be fetched.
    /// </summary>
    public async ValueTask RunScriptsAsync()
    {
        if (ScriptExecutor is not { } executor)
        {
            return;
        }

        await RunPendingScriptsAsync(executor, deferred: false);
        await RunPendingScriptsAsync(executor, deferred: true);
    }

    private async ValueTask RunPendingScriptsAsync(IScriptExecutor executor, bool deferred)
    {
        while (true)
        {
            var next = GetElementsByTagName("script").FirstOrDefault(script => IsDeferredScript(script) == deferred && IsRunnableScript(script, executor));
            if (next is null)
            {
                return;
            }

            next.ScriptAlreadyStarted = true;
            string code;
            var source = "inline";
            var external = false;
            if (next.GetAttribute("src") is { Length: > 0 } src)
            {
                if (!executor.LoadsExternalScripts)
                {
                    continue;
                }

                external = true;
                source = src;
                if (!executor.MayRun(next, src, null))
                {
                    next.DispatchTrustedEvent(new Event("error"));
                    continue;
                }

                if (await executor.LoadAsync(src) is not { } loaded)
                {
                    executor.LoadFailed(next, src);
                    next.DispatchTrustedEvent(new Event("error"));
                    continue;
                }

                code = loaded;
            }
            else
            {
                code = next.TextContent ?? string.Empty;
                if (!executor.MayRun(next, null, code))
                {
                    continue;
                }
            }

            var classic = !string.Equals(next.GetAttribute("type")?.Trim(), "module", StringComparison.OrdinalIgnoreCase);
            CurrentScript = classic && next.GetRootNode() is Document ? next : null;
            try
            {
                executor.Execute(next, code, source);
            }
            finally
            {
                CurrentScript = null;
            }

            if (external)
            {
                next.DispatchTrustedEvent(new Event("load"));
            }
        }
    }

    private static bool IsDeferredScript(Element script) => script.HasAttribute("src") && (script.HasAttribute("defer") || script.HasAttribute("async"));

    private static bool IsRunnableScript(Element script, IScriptExecutor executor)
    {
        if (!script.IsConnected || script.ScriptAlreadyStarted)
        {
            return false;
        }

        var type = script.GetAttribute("type")?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(type))
        {
            return script.GetAttribute("language") is not { } language || language.Contains("javascript", StringComparison.OrdinalIgnoreCase);
        }

        if (type == "module")
        {
            return executor.RunsModules;
        }

        return type is "text/javascript" or "application/javascript" or "application/x-javascript" or "text/ecmascript" or "application/ecmascript"
            or "text/jscript" or "text/livescript" or "text/x-javascript";
    }
}
