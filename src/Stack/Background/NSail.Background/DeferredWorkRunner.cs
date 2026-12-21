// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics.Metrics;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSail.Configuration;
using NSail.Localization;

namespace NSail.Background;

/// <summary>The single consumer of <see cref="DeferredWork"/>'s queue. One item at a time, on
/// its own scope: a second item never runs while the ambient tenant an <c>Enter</c> pinned for
/// the first is still live on this flow (data-tenancy.md, Background jobs), and the volumes this
/// exists for — a handful of notifications, never a bulk send — do not ask for more than one.
///
/// <para>A slow item costs this item's own budget and nothing past it: the timeout below is
/// what keeps a hung vendor from turning "fire and forget" into "forget forever" for
/// everybody queued behind it.</para></summary>
sealed class DeferredWorkRunner : BackgroundService
{
    readonly Meter _meter = new(DeferredWorkMetrics.MeterName);
    readonly Counter<long> _completed;

    readonly IServiceScopeFactory _scopes;
    readonly DeferredWork _queue;
    readonly ILogger<DeferredWorkRunner> _logger;
    readonly CultureInfo? _culture;
    readonly TimeSpan _timeout;

    // The configuration is optional for the harness that composes no host; a host always has
    // one, and it is where the install's language lives.
    public DeferredWorkRunner(
        IServiceScopeFactory scopes,
        DeferredWork queue,
        ILogger<DeferredWorkRunner> logger,
        IConfiguration? configuration = null)
    {
        _scopes = scopes;
        _queue = queue;
        _logger = logger;
        _culture = configuration is null ? null : CultureInfo.GetCultureInfo(configuration.Load<LanguageOptions>().Default);

        _timeout = configuration is null ? new BackgroundOptions().DeferredTimeout : configuration.Load<BackgroundOptions>().DeferredTimeout;

        _completed = _meter.CreateCounter<long>(DeferredWorkMetrics.Completed, description: "Deferred work items handled, by kind and outcome.");
    }

    public override void Dispose()
    {
        _meter.Dispose();

        base.Dispose();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var item in _queue.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                // The reader hands out what is already queued without asking the token, and the
                // host disposes its services under a queue that outlives the stop: a scope asked
                // of them throws.
                stoppingToken.ThrowIfCancellationRequested();

                await Run(item, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested || exception is HostDisposedException)
        {
            // The runner's own stop, or its host's disposal, ends it. Left to escape, the host
            // logs it as a failed service whenever it goes down without its own StopAsync (a
            // disposal after a failed start).
        }
    }

    async Task Run(DeferredWorkItem item, CancellationToken stoppingToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        budget.CancelAfter(_timeout);

        // Exactly what the request edge does (UseRequestLanguage) and BackgroundJobRunner does
        // per loop, from the other place that has no request: a deferred item runs in the
        // install's default language. Without it the queue runs invariant, LanguageProvider
        // seeds itself with "iv", and the WhatsApp channel refuses the send before the
        // transport because no account holds the template in a language nobody has — the order
        // confirmation that never reached a phone, with the mail body rendered out
        // of the base catalog beside it. Per item rather than once per loop: the item's own work
        // may switch culture for whoever it writes to, and the next item is not its reader.
        if (_culture is { } culture)
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = culture;
        }

        AsyncServiceScope? scope = null;
        Task? abandoned = null;

        // Reported once the item is released, so a release that faults reports it failed.
        string? outcome = null;

        try
        {
            scope = HostScopes.Create(_scopes);

            item.Enter(scope.Value.ServiceProvider);

            var work = item.Work(scope.Value.ServiceProvider, budget.Token);

            try
            {
                // The token only asks: work that ignores it would hold this single consumer
                // while the queue grows, so past the grace the item is abandoned.
                await work.WaitAsync(_timeout + BackgroundOptions.Grace(_timeout), stoppingToken).ConfigureAwait(false);
            }
            catch (TimeoutException) when (!work.IsCompleted)
            {
                abandoned = work;

                throw;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested && !work.IsCompleted)
            {
                // The host stopped and the item has not: its scope is released when it ends.
                abandoned = work;

                throw;
            }

            outcome = DeferredWorkMetrics.Succeeded;
        }
        catch (OperationCanceledException exception) when (stoppingToken.IsCancellationRequested || exception is HostDisposedException)
        {
            throw;
        }
        catch (Exception exception) when (abandoned is not null || (exception is OperationCanceledException && budget.IsCancellationRequested))
        {
            // The budget fired and not the host: the item ran past its own timeout, not past
            // shutdown.
            outcome = DeferredWorkMetrics.TimedOut;

            if (abandoned is null)
            {
                _logger.LogError("Deferred work timed out after {Timeout}; the queue continues with the next item.", _timeout);
            }
            else
            {
                _logger.LogError("Deferred work ignored its token and was abandoned after {Timeout}; the queue continues with the next item.", _timeout);
            }
        }
        catch (Exception exception)
        {
            outcome = DeferredWorkMetrics.Failed;

            _logger.LogError(exception, "Deferred work failed; the queue continues with the next item.");
        }
        finally
        {
            // Caught here: a fault out of the finally would end the queue's single consumer.
            try
            {
                await Abandonment.Release(scope, abandoned, null, _logger, "Deferred work", item.Tenant.Slug).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                outcome = DeferredWorkMetrics.Failed;

                _logger.LogError(exception, "Deferred work could not be released; the queue continues with the next item.");
            }

            if (outcome is not null)
            {
                Report(item.Kind, outcome);
            }
        }
    }

    void Report(string kind, string outcome)
    {
        _completed.Add(
            1,
            new KeyValuePair<string, object?>(DeferredWorkMetrics.KindTag, kind),
            new KeyValuePair<string, object?>(DeferredWorkMetrics.OutcomeTag, outcome));
    }
}
