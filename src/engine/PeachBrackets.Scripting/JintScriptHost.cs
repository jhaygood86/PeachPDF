using Microsoft.Extensions.Logging;
using PeachBrackets.Scripting.Internal;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace PeachBrackets.Scripting;

/// <summary>
/// An <see cref="IScriptHost"/> that runs a document's JavaScript with the Jint interpreter. Give one to
/// <see cref="HtmlDocumentOptions.ScriptHost"/> (or PeachPDF's <c>PdfGenerateConfig.ScriptHost</c>) to turn scripting on.
/// </summary>
/// <remarks>
/// Each document gets its own JavaScript engine, so one host may be shared by any number of documents, including ones loading at the same time.
/// The scripts see a window, a document and the DOM of the parsed page; timers and animation frames run on a virtual clock until the page settles
/// (see <see cref="JintScriptOptions.MaxVirtualTime"/>). A script that throws is reported through <see cref="JintScriptOptions.Logger"/> and
/// does not stop the document from loading.
/// </remarks>
/// <param name="options">what scripts may do; null for the defaults</param>
public sealed class JintScriptHost(JintScriptOptions? options = null) : IScriptHost
{
    private readonly JintScriptOptions _options = options ?? new JintScriptOptions();

    /// <summary>The options the host runs scripts with.</summary>
    public JintScriptOptions Options => _options;

    /// <inheritdoc />
    public async ValueTask RunAsync(ScriptHostServices services, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(services);

        ScriptRuntime runtime;
        try
        {
            runtime = new ScriptRuntime(services, _options, cancellationToken);
        }
        catch (Exception error) when (error is TimeoutException or Jint.Runtime.MemoryLimitExceededException or Jint.Runtime.RecursionDepthOverflowException)
        {
            // The engine's own setup ran past a limit (a machine too busy for the script timeout): the page loads as it would without scripts, and the run goes on.
            _options.Logger?.Log(LogLevel.Error, ScriptLogEvents.ScriptFailed, error, "The script engine could not be started: {Message}", error.Message);
            return;
        }
        services.HostState = runtime;
        await runtime.RunAsync();

        // A script that asked to be called after layout (a post-layout function or a complete listener) keeps the document, and the engine, live.
        services.KeepAlive = runtime.WantsLayoutCallbacks || _options.KeepAliveForInput;
    }

    /// <inheritdoc />
    public async ValueTask<bool> LayoutCompletedAsync(ScriptHostServices document, ScriptLayout layout, CancellationToken cancellationToken = default) =>
        document.HostState is ScriptRuntime runtime && await runtime.RunPostLayoutAsync(layout);

    /// <inheritdoc />
    public async ValueTask LayoutFinishedAsync(ScriptHostServices document, ScriptLayout layout, CancellationToken cancellationToken = default)
    {
        if (document.HostState is ScriptRuntime runtime)
            await runtime.RunCompleteAsync(layout);
    }

    /// <inheritdoc />
    public ValueTask<bool> DispatchInputAsync(ScriptHostServices document, PeachBrackets.Dom.Node? target, ScriptInput input, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(document.HostState is not ScriptRuntime runtime || runtime.DispatchInput(target, input));

    /// <inheritdoc />
    public string? EvaluateFunction(ScriptHostServices document, string name, IReadOnlyList<string> arguments) =>
        (document.HostState as ScriptRuntime)?.CallScriptFunction(name, arguments);

    /// <inheritdoc />
    public void DocumentUnloading(ScriptHostServices document) => (document.HostState as ScriptRuntime)?.UnloadPage();

    /// <inheritdoc />
    public void DocumentClosed(ScriptHostServices document)
    {
        (document.HostState as ScriptRuntime)?.DetachApis();
        (document.HostState as ScriptRuntime)?.DisposeMedia();
        document.HostState = null;
    }
}
