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
    private readonly Dictionary<DomNode, NodeObject> _wrappers = [];
    private bool _reporting;

    private ScriptMemoryConstraint? _memoryConstraint;

    public ScriptRuntime(ScriptHostServices services, JintScriptOptions options, CancellationToken cancellationToken)
    {
        Services = services;
        Document = services.Document;
        services.LiveMediaPosition = LiveMediaPosition;
        _options = options;
        _cancellation = cancellationToken;

        Engine = new Engine(engine =>
        {
            if (options.ScriptTimeout > TimeSpan.Zero) engine.TimeoutInterval(options.ScriptTimeout);
            if (options.MaxRecursionDepth > 0) engine.LimitRecursion(options.MaxRecursionDepth);
            // A policy without 'unsafe-eval' stops eval() and the Function constructor from compiling a string.
            if (!services.ContentSecurityPolicy.AllowsEval()) engine.Host.StringCompilationAllowed = false;
            if (options.MemoryLimitBytes > 0) engine.Constraint(_memoryConstraint = new ScriptMemoryConstraint(options.MemoryLimitBytes, () => Services.EngineWorkBytes));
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
        Engine.Evaluate(StorageScripts.Source).Call(JsValue.Undefined, [Engine.Global, randomBytes, Js.Function(Engine, "store", 4, (_, args) => StoreOperation(args))]);
        InstallCookieStore();
        InstallHostApis();
        services.PolicyViolated += ReportPolicyViolation;
    }

    // The standard's securitypolicyviolation event: fired at the document, bubbling to the window.
    private void ReportPolicyViolation(PeachBrackets.Security.ContentSecurityPolicyViolation violation)
    {
        var made = CreateEvent("securitypolicyviolation", bubbles: true, cancelable: false);
        made.Trusted = true;
        void Set(string name, JsValue value) => made.FastSetProperty(name, new PropertyDescriptor(value, PropertyFlag.AllForbidden));
        Set("documentURI", Js.Str(Services.BaseUri?.AbsoluteUri ?? string.Empty));
        Set("blockedURI", Js.Str(violation.BlockedUri));
        Set("effectiveDirective", Js.Str(violation.EffectiveDirective));
        Set("violatedDirective", Js.Str(violation.ViolatedDirective));
        Set("originalPolicy", Js.Str(violation.OriginalPolicy));
        Set("disposition", Js.Str(violation.ReportOnly ? "report" : "enforce"));
        Set("statusCode", Js.Num(0));
        Set("sample", Js.Str(string.Empty));
        Set("lineNumber", Js.Num(0));
        Set("columnNumber", Js.Num(0));
        Set("sourceFile", Js.Str(string.Empty));
        DispatchEvent(DocumentObject, made);
        SendPolicyReports(violation);
    }

    // The legacy report-uri: the violation is posted as a JSON "csp-report" (application/csp-report) to each address the policy names. A report that cannot be sent is lost, as in a browser.
    private void SendPolicyReports(PeachBrackets.Security.ContentSecurityPolicyViolation violation)
    {
        if (Services.BaseUri is not { } baseUri)
            return;

        // A policy with report-to uses it and ignores report-uri.
        if (SendReportToEndpoint(violation, baseUri))
            return;

        var directive = violation.OriginalPolicy.Split(';').Select(part => part.Trim()).FirstOrDefault(part => part.StartsWith("report-uri", StringComparison.OrdinalIgnoreCase) && (part.Length == 10 || char.IsWhiteSpace(part[10])));
        if (directive is null)
            return;

        using var stream = new System.IO.MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteStartObject("csp-report");
            writer.WriteString("document-uri", baseUri.AbsoluteUri);
            writer.WriteString("blocked-uri", violation.BlockedUri);
            writer.WriteString("effective-directive", violation.EffectiveDirective);
            writer.WriteString("violated-directive", violation.ViolatedDirective);
            writer.WriteString("original-policy", violation.OriginalPolicy);
            writer.WriteString("disposition", violation.ReportOnly ? "report" : "enforce");
            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        var body = stream.ToArray();
        foreach (var token in directive.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1))
        {
            if (!Uri.TryCreate(baseUri, token, out var target) || target.Scheme is not ("http" or "https"))
                continue;

            try
            {
                Services.SendAsync(new ScriptNetworkRequest("POST", target, [new("Content-Type", "application/csp-report")], body)).AsTask().GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A report that could not be delivered is not the page's concern.
            }
        }
    }

    // report-to: the group the policy names is looked up in the document's Reporting-Endpoints header (name="url") and, for the older form, its Report-To header (a JSON group with endpoints);
    // the violation is posted there as a Reporting API "csp-violation" report. The legacy report-uri is used only when the policy has no report-to.
    private bool SendReportToEndpoint(PeachBrackets.Security.ContentSecurityPolicyViolation violation, Uri baseUri)
    {
        var directive = violation.OriginalPolicy.Split(';').Select(part => part.Trim()).FirstOrDefault(part => part.StartsWith("report-to", StringComparison.OrdinalIgnoreCase) && part.Length > 9 && char.IsWhiteSpace(part[9]));
        var group = directive?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault();
        if (group is null)
            return false;

        var targets = new List<Uri>();
        if (Services.ResponseHeader("Reporting-Endpoints") is { } endpoints)
        {
            foreach (var entry in endpoints.Split(','))
            {
                var parts = entry.Split('=', 2);
                if (parts.Length == 2 && parts[0].Trim() == group && Uri.TryCreate(baseUri, parts[1].Trim().Trim('"'), out var endpoint))
                    targets.Add(endpoint);
            }
        }

        if (targets.Count == 0 && Services.ResponseHeader("Report-To") is { } legacy)
        {
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse("[" + legacy + "]");
                foreach (var item in json.RootElement.EnumerateArray())
                {
                    if (item.ValueKind != System.Text.Json.JsonValueKind.Object || !item.TryGetProperty("group", out var name) || name.GetString() != group
                        || !item.TryGetProperty("endpoints", out var list) || list.ValueKind != System.Text.Json.JsonValueKind.Array)
                        continue;

                    foreach (var endpoint in list.EnumerateArray())
                    {
                        if (endpoint.TryGetProperty("url", out var url) && url.GetString() is { } text && Uri.TryCreate(baseUri, text, out var made))
                            targets.Add(made);
                    }
                }
            }
            catch (System.Text.Json.JsonException)
            {
                // A header that is not JSON names no endpoint.
            }
        }

        if (targets.Count == 0)
            return true;

        using var stream = new System.IO.MemoryStream();
        using (var writer = new System.Text.Json.Utf8JsonWriter(stream))
        {
            writer.WriteStartArray();
            writer.WriteStartObject();
            writer.WriteString("type", "csp-violation");
            writer.WriteNumber("age", 0);
            writer.WriteString("url", baseUri.AbsoluteUri);
            writer.WriteString("user_agent", "PeachBrackets");
            writer.WriteStartObject("body");
            writer.WriteString("documentURL", baseUri.AbsoluteUri);
            writer.WriteString("blockedURL", violation.BlockedUri);
            writer.WriteString("effectiveDirective", violation.EffectiveDirective);
            writer.WriteString("originalPolicy", violation.OriginalPolicy);
            writer.WriteString("disposition", violation.ReportOnly ? "report" : "enforce");
            writer.WriteNumber("statusCode", 0);
            writer.WriteEndObject();
            writer.WriteEndObject();
            writer.WriteEndArray();
        }

        var body = stream.ToArray();
        foreach (var target in targets.Where(t => t.Scheme is "http" or "https"))
        {
            try
            {
                Services.SendAsync(new ScriptNetworkRequest("POST", target, [new("Content-Type", "application/reports+json")], body)).AsTask().GetAwaiter().GetResult();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // A report that could not be delivered is not the page's concern.
            }
        }

        return true;
    }

    public Engine Engine { get; }

    /// <summary>The services of the page's own document (layout reads, fonts, images, media, the network).</summary>
    public ScriptHostServices Services { get; }

    /// <summary>The page's own document.</summary>
    public DomDocument Document { get; }

    public WindowObject Window { get; }

    public NodeObject DocumentObject => Wrap(Document);

    /// <summary>The script that is running, for <c>document.currentScript</c>.</summary>
    public DomElement? CurrentScript => Document.CurrentScript;

    public string ReadyState { get; private set; } = "loading";

    public NodeObject Wrap(DomNode node)
    {
        if (_wrappers.TryGetValue(node, out var existing))
            return existing;

        var owner = DocumentOf(node);
        var prototype = node switch
        {
            DomDocument document => document.IsHtml || _plainDocuments.Contains(document) ? DocumentPrototype : XmlDocumentPrototype,
            DomElement element => ElementPrototypeFor(element.LocalName),
            DomText text => text is PeachBrackets.Dom.CDataSection ? CDataPrototype : TextPrototype,
            DomComment => CommentPrototype,
            DomProcessingInstruction => ProcessingInstructionPrototype,
            DomDocumentType => DocumentTypePrototype,
            DomShadowRoot => ShadowRootPrototype,
            _ => FragmentPrototype,
        };

        WatchDocument(owner);
        Serve(owner);
        var wrapper = new NodeObject(this, node, prototype);
        _wrappers[node] = wrapper;
        return wrapper;
    }

    public JsValue WrapOrNull(DomNode? node) => node is null ? JsValue.Null : Wrap(node);

    public JsValue WrapList(IEnumerable<DomNode> nodes, bool collection = false)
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
        var layoutBefore = Services.ProbeTime;
        var buildsBefore = Services.ProbeBuilds;
        var updatesBefore = Services.ProbeUpdates;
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
                WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"A callback took {watch.ElapsedMilliseconds} ms ({(Services.ProbeTime - layoutBefore).TotalMilliseconds:F0} ms answering layout reads: {Services.ProbeBuilds - buildsBefore} loaded again, {Services.ProbeUpdates - updatesBefore} brought up to date): {text[..Math.Min(text.Length, 160)].ReplaceLineEndings(" ")}");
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
    public async ValueTask RunAsync(bool playTimers = true)
    {
        // The host's scripts run first, whether or not the document's own do.
        foreach (var userScript in _options.UserScripts)
            Execute(userScript.Code, userScript.Name);

        // Scripts that are not deferred run in document order; one a script adds is found by looking again each time.
        if (_options.RunAuthorScripts)
        {
            Document.ScriptExecutor = new Executor(this);
            await Document.RunScriptsAsync();
        }

        ReadyState = "interactive";
        FireEvent(DocumentObject, "readystatechange", bubbles: false, cancelable: false);
        Document.RunAutofocus();
        FireEvent(DocumentObject, "DOMContentLoaded", bubbles: true, cancelable: false);
        RunMicrotasks();

        await Services.LoadFontFacesAsync();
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
        FirePageTransition("pageshow");
        RunMicrotasks();

        // The canvases that make their children drawable paint once the page has loaded.
        StartInitialCanvasPaints();
        StartInitialMedia();
        phase.Restart();
        if (playTimers)
            await PlayTimersAsync();
        if (phase.ElapsedMilliseconds >= 500)
            WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"Timers took {phase.ElapsedMilliseconds} ms");
        if (Services.ProbeBuilds > 0 || Services.ProbeUpdates > 0)
            WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"Layout reads loaded the document again {Services.ProbeBuilds} times and brought it up to date {Services.ProbeUpdates} times ({Services.ProbeUpdateTime.TotalMilliseconds:F0} ms of the updates), {Services.ProbeTime.TotalMilliseconds:F0} ms in all"
                + (Services.ProbeRefusals is { Length: > 0 } refusals ? $"; what could not be followed: {refusals}" : string.Empty));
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
            var code = await runtime.Services.LoadTextAsync(address);
            if (fetch.ElapsedMilliseconds >= 500)
                runtime.WriteLog(LogLevel.Information, ScriptLogEvents.PendingWork, $"Script fetch took {fetch.ElapsedMilliseconds} ms [{address}]");
            return code;
        }

        public bool MayRun(PeachBrackets.Dom.Element script, string? address, string? code) => runtime.Services.MayRunScript(script, address, code);

        public void Execute(PeachBrackets.Dom.Element script, string code, string source) => runtime.Execute(code, source);

        public void LoadFailed(PeachBrackets.Dom.Element script, string address) =>
            runtime.WriteLog(LogLevel.Error, ScriptLogEvents.ScriptLoadFailed, $"The script '{address}' could not be loaded.");
    }
}
