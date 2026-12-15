// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;

namespace NSail.BaseServices.Wasm.Telemetry;

/// <summary>What an <c>ErrorBoundary</c> reports to: the error splash is where the person reads
/// "something went wrong", and this is the line the crew reads instead. It logs, and the
/// provider below it is what carries the line to the server, so the console keeps it too.</summary>
public sealed class BrowserErrorBoundaryLogger : IErrorBoundaryLogger
{
    public const string Category = "NSail.ErrorBoundary";

    readonly ILogger _logger;

    public BrowserErrorBoundaryLogger(ILoggerFactory loggers)
    {
        _logger = loggers.CreateLogger(Category);
    }

    public ValueTask LogErrorAsync(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        _logger.LogError(exception, "An error boundary caught an unhandled exception");

        return ValueTask.CompletedTask;
    }
}
