using Acornima;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Microsoft.Extensions.Logging;
using PeachBrackets.ScriptHosting;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PeachBrackets.Scripting.Internal;

/// <summary>One document's JavaScript: an engine with a window and the DOM of the parsed page, the scripts run in order, and a virtual clock for timers.</summary>
internal sealed partial class ScriptRuntime
{
    private readonly JintScriptOptions _options;
    private readonly Dictionary<ScriptNode, NodeObject> _wrappers = [];
    private bool _reporting;

    private ScriptMemoryConstraint? _memoryConstraint;

    public ScriptRuntime(ScriptDocument document, JintScriptOptions options, CancellationToken cancellationToken)
    {
        Document = document;
        document.LiveMediaPosition = LiveMediaPosition;
        _options = options;
        _cancellation = cancellationToken;

        Engine = new Engine(engine =>
        {
            if (options.ScriptTimeout > TimeSpan.Zero) engine.TimeoutInterval(options.ScriptTimeout);
            if (options.MaxRecursionDepth > 0) engine.LimitRecursion(options.MaxRecursionDepth);
            if (options.MemoryLimitBytes > 0) engine.Constraint(_memoryConstraint = new ScriptMemoryConstraint(options.MemoryLimitBytes, () => Document.EngineWorkBytes));
            engine.CancellationToken(cancellationToken);
        });

        if (_memoryConstraint is not null)
            _memoryConstraint.Engine = Engine;

        InstallPrototypes();
        Window = InstallWindow();

        // Extends the CSS object the window just defined, so it comes after it.
        Engine.Execute(ColorScripts.Source);
        Engine.Execute(AtomicsScripts.Source);

        // Web Storage, and the random part of Web Crypto, whose bytes are the platform's cryptographic generator's.
        var randomBytes = Js.Function(Engine, "randomBytes", 1, (_, args) =>
            Js.Array(Engine, [.. System.Security.Cryptography.RandomNumberGenerator.GetBytes(Math.Clamp((int)TypeConverter.ToNumber(Js.Arg(args, 0)), 0, 65536)).Select(b => Js.Num(b))]));
        Engine.Evaluate(StorageScripts.Source).Call(JsValue.Undefined, [Engine.Global, randomBytes]);
        InstallHostApis();
    }

    public Engine Engine { get; }

    public ScriptDocument Document { get; }

    public WindowObject Window { get; }

    public NodeObject DocumentObject => Wrap(Document.Root);

    /// <summary>The script that is running, for <c>document.currentScript</c>.</summary>
    public ScriptNode? CurrentScript => Document.Dom.CurrentScript is { } script ? Document.Wrap(script) : null;

    public string ReadyState { get; private set; } = "loading";

    public NodeObject Wrap(ScriptNode node)
    {
        if (_wrappers.TryGetValue(node, out var existing))
            return existing;

        var prototype = node.Kind switch
        {
            ScriptNodeKind.Document => node.OwnerDocument.IsHtml || _plainDocuments.Contains(node.OwnerDocument) ? DocumentPrototype : XmlDocumentPrototype,
            ScriptNodeKind.Element => ElementPrototypeFor(node.TagName),
            ScriptNodeKind.Text => node.IsCDataSection ? CDataPrototype : TextPrototype,
            ScriptNodeKind.Comment => CommentPrototype,
            ScriptNodeKind.ProcessingInstruction => ProcessingInstructionPrototype,
            ScriptNodeKind.DocumentType => DocumentTypePrototype,
            ScriptNodeKind.ShadowRoot => ShadowRootPrototype,
            _ => FragmentPrototype,
        };

        WatchDocument(node.OwnerDocument);
        Serve(node.OwnerDocument);
        var wrapper = new NodeObject(this, node, prototype);
        _wrappers[node] = wrapper;
        return wrapper;
    }

    public JsValue WrapOrNull(ScriptNode? node) => node is null ? JsValue.Null : Wrap(node);

    public JsValue WrapList(IEnumerable<ScriptNode> nodes, bool collection = false)
    {
        var list = (ObjectInstance)Js.Array(Engine, [.. nodes.Select(n => (JsValue)Wrap(n))]);
        list.Prototype = collection ? HtmlCollectionPrototype : NodeListPrototype;
        return list;
    }

    /// <summary>Writes to the options' logger, if there is one.</summary>
    public void WriteLog(LogLevel level, EventId id, string text) => _options.Logger?.Log(level, id, text);

    public Exception TypeError(string message) => new JavaScriptException(Engine.Intrinsics.TypeError, message);

    private static bool IsScriptFailure(Exception error) =>
        error is JavaScriptException or ParseErrorException or TimeoutException or RecursionDepthOverflowException or StatementsCountOverflowException
            or MemoryLimitExceededException or InvalidOperationException or ArgumentException;

    public void ReportError(Exception error, string? source = null)
    {
        var text = error switch
        {
            JavaScriptException js => "Uncaught " + js.Message + (js.Location.Start.Line > 0 ? $" (line {js.Location.Start.Line})" : string.Empty),
            ParseErrorException parse => "SyntaxError: " + parse.Message,
            _ => error.GetType().Name + ": " + error.Message,
        };

        // Which script it was, for a page that has many.
        if (!string.IsNullOrEmpty(source))
            text += " [" + source + "]";

        // A worker's error is the page's to hear of as an error event on the Worker object; the log gets it as information.
        WriteLog(IsWorker ? LogLevel.Information : LogLevel.Error, IsWorker ? ScriptLogEvents.WorkerFailed : ScriptLogEvents.ScriptFailed, text);
        ForwardErrorToParent(text, error is JavaScriptException thrownError ? thrownError.Error : JsValue.Undefined);
        if (_reporting)
            return;

        var detail = error is JavaScriptException thrown ? thrown.Error : JsValue.Undefined;
        var errorEvent = CreateEvent("error", false, true);
        errorEvent.FastSetProperty("message", new PropertyDescriptor(Js.Str(text), PropertyFlag.AllForbidden));
        errorEvent.FastSetProperty("error", new PropertyDescriptor(detail, PropertyFlag.AllForbidden));
        _reporting = true;
        try
        {
            DispatchEvent(Window, errorEvent);
        }
        finally
        {
            _reporting = false;
        }
    }

    /// <summary>Runs a function the page gave, reporting what it throws instead of letting it end the run.</summary>
    public JsValue? Call(JsValue function, JsValue self, params JsValue[] args)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var layoutBefore = Document.ProbeTime;
        var buildsBefore = Document.ProbeBuilds;
        var updatesBefore = Document.ProbeUpdates;
        try
        {
            var result = Engine.Call(function, self, args);
            RunMicrotasks();
            return result;
        }
        catch (Exception error) when (IsScriptFailure(error))
        {
            ReportError(error);
            return null;
        }
        finally
        {
            if (watch.ElapsedMilliseconds >= 300)
            {
                var text = function.IsObject() ? (function.ToString() ?? string.Empty) : string.Empty;
                WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"A callback took {watch.ElapsedMilliseconds} ms ({(Document.ProbeTime - layoutBefore).TotalMilliseconds:F0} ms answering layout reads: {Document.ProbeBuilds - buildsBefore} loaded again, {Document.ProbeUpdates - updatesBefore} brought up to date): {text[..Math.Min(text.Length, 160)].ReplaceLineEndings(" ")}");
            }
        }
    }

    public void RunMicrotasks()
    {
        try
        {
            Engine.Advanced.ProcessTasks();
        }
        catch (Exception error) when (IsScriptFailure(error))
        {
            ReportError(error);
        }
    }

    private void Execute(string code, string source)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            Engine.Execute(code, source);
            RunMicrotasks();
        }
        catch (Exception error) when (IsScriptFailure(error))
        {
            ReportError(error, source);
        }
        finally
        {
            // A script that holds up the page for long enough to notice says which it was.
            if (watch.ElapsedMilliseconds >= 500)
                WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"Script took {watch.ElapsedMilliseconds} ms [{source}]");
        }
    }

    /// <summary>Runs the document's scripts, fires its load events and plays the timers until the page settles.</summary>
    public async ValueTask RunAsync()
    {
        // The host's scripts run first, whether or not the document's own do.
        foreach (var userScript in _options.UserScripts)
            Execute(userScript.Code, userScript.Name);

        // Scripts that are not deferred run in document order; one a script adds is found by looking again each time.
        if (_options.RunAuthorScripts)
        {
            Document.Dom.ScriptExecutor = new Executor(this);
            await Document.Dom.RunScriptsAsync();
        }

        ReadyState = "interactive";
        FireEvent(DocumentObject, "readystatechange", bubbles: false, cancelable: false);
        Document.Dom.RunAutofocus();
        FireEvent(DocumentObject, "DOMContentLoaded", bubbles: true, cancelable: false);
        RunMicrotasks();

        await Document.LoadFontFacesAsync();
        await RunFontLoadsAsync();

        var phase = System.Diagnostics.Stopwatch.StartNew();
        await LoadInitialImagesAsync();
        RunMicrotasks();
        if (phase.ElapsedMilliseconds >= 500)
            WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"Images took {phase.ElapsedMilliseconds} ms");
        LoadInitialFrames();
        RunMicrotasks();

        ReadyState = "complete";
        FireEvent(DocumentObject, "readystatechange", bubbles: false, cancelable: false);
        FireEvent(Window, "load", bubbles: false, cancelable: false);
        RunMicrotasks();

        // The canvases that make their children drawable paint once the page has loaded.
        StartInitialCanvasPaints();
        StartInitialMedia();
        phase.Restart();
        await PlayTimersAsync();
        if (phase.ElapsedMilliseconds >= 500)
            WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"Timers took {phase.ElapsedMilliseconds} ms");
        if (Document.ProbeBuilds > 0 || Document.ProbeUpdates > 0)
            WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"Layout reads loaded the document again {Document.ProbeBuilds} times and brought it up to date {Document.ProbeUpdates} times ({Document.ProbeUpdateTime.TotalMilliseconds:F0} ms of the updates), {Document.ProbeTime.TotalMilliseconds:F0} ms in all"
                + (Document.ProbeRefusals is { Length: > 0 } refusals ? $"; what could not be followed: {refusals}" : string.Empty));
        ReportPendingWork();
    }

    // What the document asks of the runtime for the scripts it runs (the HTML standard's script processing model is the document's).
    private sealed class Executor(ScriptRuntime runtime) : PeachBrackets.Dom.IScriptExecutor
    {
        public bool RunsModules => runtime._options.RunModuleScripts;

        public bool LoadsExternalScripts => runtime._options.LoadExternalScripts;

        public async ValueTask<string?> LoadAsync(string address)
        {
            var fetch = System.Diagnostics.Stopwatch.StartNew();
            var code = await runtime.Document.LoadTextAsync(address);
            if (fetch.ElapsedMilliseconds >= 500)
                runtime.WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"Script fetch took {fetch.ElapsedMilliseconds} ms [{address}]");
            return code;
        }

        public void Execute(PeachBrackets.Dom.Element script, string code, string source) => runtime.Execute(code, source);

        public void LoadFailed(PeachBrackets.Dom.Element script, string address) =>
            runtime.WriteLog(LogLevel.Error, ScriptLogEvents.ScriptLoadFailed, $"The script '{address}' could not be loaded.");
    }
}
