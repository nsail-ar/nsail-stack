// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NSail.Telemetry;

/// <summary>Says at start that the write pair is half set, on a host that was allowed to
/// start anyway (Development).</summary>
sealed class HalfCredentialWarning : IHostedService
{
    readonly TelemetryOptions _options;
    readonly ILogger<HalfCredentialWarning> _logger;

    public HalfCredentialWarning(TelemetryOptions options, ILogger<HalfCredentialWarning> logger)
    {
        _options = options;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _logger.LogWarning(
            "Telemetry exports nothing: {Missing} is not set, and export needs both Telemetry:Endpoint and Telemetry:Authorization.",
            string.IsNullOrWhiteSpace(_options.Endpoint) ? "Telemetry:Endpoint" : "Telemetry:Authorization");

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
