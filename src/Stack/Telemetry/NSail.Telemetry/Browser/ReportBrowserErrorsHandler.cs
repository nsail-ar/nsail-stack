// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using NSail.Injection.Annotations;
using NSail.Messaging;
using NSail.Problems;
using NSail.Security;

namespace NSail.Telemetry.Browser;

// The browser's errors re-enter the server's own pipeline as log records, so they leave through
// the exporter and the scrubber like every other line: the type and the frames, the source and
// the session, and nothing the person could have typed. The page and the tenant are span tags,
// joined to the records by the traceId. A page's error whose first frame, the one that threw,
// names no script URL came from a script injected into the page (an automation's evaluate, an
// extension's), not one the page loaded, and is not the product's to log: the frames below it may
// name the page when the injected code wraps a browser API the page calls.
[Injectable]
public sealed partial class ReportBrowserErrorsHandler : IHandler<ReportBrowserErrors>
{
    public const string PageTag = "nsail.browser.page";

    public const string SessionTag = "nsail.browser.session";

    public const string TenantTag = "nsail.browser.tenant";

    const string CategoryPrefix = "Browser.";

    readonly ILoggerFactory _loggers;

    readonly BrowserErrorBudget _budget;

    readonly SessionProvider? _sessions;

    public ReportBrowserErrorsHandler(ILoggerFactory loggers, BrowserErrorBudget budget, IServiceProvider services)
    {
        _loggers = loggers;
        _budget = budget;
        _sessions = services.GetService<SessionProvider>();
    }

    public Task Handle(ReportBrowserErrors message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var errors = message.Errors.Where(error => !Injected(error)).ToList();

        if (errors.Count == 0)
        {
            return Task.CompletedTask;
        }

        if (!_budget.TrySpend(message.Session, errors.Count))
        {
            throw new BusinessException(SecurityProblem.TooManyRequests(nameof(ReportBrowserErrors)));
        }

        var span = Activity.Current;

        span?.SetTag(PageTag, BrowserPage.Shape(message.Page));
        span?.SetTag(SessionTag, message.Session.ToString());

        if ((_sessions?.Session.Tenant ?? _sessions?.Session.Domain) is { Length: > 0 } tenant)
        {
            span?.SetTag(TenantTag, tenant);
        }

        foreach (var error in errors)
        {
            var logger = _loggers.CreateLogger(CategoryPrefix + _budget.Category(error.Category.Length == 0 ? "Unknown" : error.Category));
            var exception = new BrowserException(error.Type.Length == 0 ? "Unknown" : error.Type, BrowserPage.Frames(error.Stack));

            logger.LogError(exception, "Browser error {Source} in session {Session}", error.Source, message.Session);
        }

        return Task.CompletedTask;
    }

    // Only the page's own sources: the WebAssembly reporter's frames are .NET frames, which name
    // no script URL either. An error with no frames at all says nothing of where it came from.
    static bool Injected(BrowserErrorModel error)
    {
        if (error.Source is not (BrowserErrorSource.Window or BrowserErrorSource.Promise)
            || string.IsNullOrWhiteSpace(error.Stack))
        {
            return false;
        }

        var thrower = error.Stack.Split('\n').First(line => !string.IsNullOrWhiteSpace(line));

        return !ScriptUrl().IsMatch(thrower);
    }

    [GeneratedRegex(@"https?://", RegexOptions.IgnoreCase)]
    private static partial Regex ScriptUrl();
}
