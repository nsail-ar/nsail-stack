// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using Microsoft.Extensions.Logging;
using NSail.Injection.Annotations;
using NSail.Messaging;
using NSail.Problems;
using NSail.Security;

namespace NSail.Telemetry.Browser;

// The browser's errors re-enter the server's own pipeline as log records, so they leave through
// the exporter and the scrubber like every other line: the type and the frames, the source and
// the session, and nothing the person could have typed. The page and the tenant are span tags,
// joined to the records by the traceId.
[Injectable]
public sealed class ReportBrowserErrorsHandler : IHandler<ReportBrowserErrors>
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
        _sessions = services.GetService(typeof(SessionProvider)) as SessionProvider;
    }

    public Task Handle(ReportBrowserErrors message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (message.Errors.Count == 0)
        {
            return Task.CompletedTask;
        }

        if (!_budget.TrySpend(message.Session, message.Errors.Count))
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

        foreach (var error in message.Errors)
        {
            var logger = _loggers.CreateLogger(CategoryPrefix + _budget.Category(error.Category.Length == 0 ? "Unknown" : error.Category));
            var exception = new BrowserException(error.Type.Length == 0 ? "Unknown" : error.Type, BrowserPage.Frames(error.Stack));

            logger.LogError(exception, "Browser error {Source} in session {Session}", error.Source, message.Session);
        }

        return Task.CompletedTask;
    }
}
