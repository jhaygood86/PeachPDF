using Microsoft.Extensions.Logging;
using System;
using System.IO;

namespace PeachBrackets.WinUI.Example;

/// <summary>
/// Where the scripts of a page say what they have to say and what goes wrong (a script that throws, one that cannot be loaded, what a page was still
/// waiting for): <c>scripts.log</c> beside the program, so what a real site's scripts do can be read after it has loaded.
/// </summary>
internal sealed class ScriptLog : ILogger
{
    private static readonly object Gate = new();

    public static string Path { get; } = System.IO.Path.Combine(AppContext.BaseDirectory, "scripts.log");

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        var line = $"{DateTime.Now:HH:mm:ss.fff} {logLevel,-11} {eventId.Name,-16} {formatter(state, exception).ReplaceLineEndings(" | ")}{Environment.NewLine}";
        lock (Gate)
            File.AppendAllText(Path, line);
    }

    /// <summary>Starts the log of a new page.</summary>
    public static void Begin(string address)
    {
        lock (Gate)
            File.AppendAllText(Path, $"{Environment.NewLine}== {DateTime.Now:HH:mm:ss} {address}{Environment.NewLine}");
    }
}
