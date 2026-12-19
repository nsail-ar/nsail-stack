// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NSail.Telemetry.Browser;

namespace NSail.BaseServices.Wasm.Telemetry;

/// <summary>Hands every log call at Error or above to the queue that reports it to the server.
/// What it keeps is the category, the exception's type and its frames: the message template
/// and the arguments stay in the browser's console, where only the person at the screen reads
/// them.</summary>
public sealed partial class BrowserLoggerProvider : ILoggerProvider
{
    // The export's own transport: its failure is logged by the very pipe that is broken, so
    // reporting it would report itself.
    static readonly string[] Transport = ["System.Net.Http", "Microsoft.Extensions.Http", "NSail.Messaging"];

    readonly BrowserErrorQueue _queue;

    public BrowserLoggerProvider(BrowserErrorQueue queue)
    {
        _queue = queue;
    }

    public ILogger CreateLogger(string categoryName)
    {
        return new BrowserLogger(categoryName, _queue);
    }

    public void Dispose()
    {
    }

    internal static string Safe(string? value, int length)
    {
        var clean = Unsafe().Replace(value ?? string.Empty, "_");

        return clean.Length > length ? clean[..length] : clean;
    }

    [GeneratedRegex(@"[^A-Za-z0-9_.`+<>\-]")]
    private static partial Regex Unsafe();

    sealed class BrowserLogger : ILogger
    {
        readonly string _category;

        readonly BrowserErrorQueue _queue;

        public BrowserLogger(string category, BrowserErrorQueue queue)
        {
            _category = category;
            _queue = queue;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return logLevel >= LogLevel.Error && !Transport.Any(prefix => _category.StartsWith(prefix, StringComparison.Ordinal));
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            _queue.Add(new BrowserErrorModel
            {
                Source = _category == BrowserErrorBoundaryLogger.Category ? BrowserErrorSource.Boundary : BrowserErrorSource.Log,
                Category = Safe(_category, 200),
                Type = Safe(exception?.GetType().FullName, 200),
                Stack = exception?.StackTrace is { } stack ? (stack.Length > 4000 ? stack[..4000] : stack) : string.Empty,
            });
        }
    }
}
