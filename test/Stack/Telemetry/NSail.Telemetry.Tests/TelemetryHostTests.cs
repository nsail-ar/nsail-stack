// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics.Metrics;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSail.Background;
using NSail.BaseServices.WebApi;
using NSail.Configuration;
using NSail.Consulting.Patients;
using NSail.Data;
using NSail.Messaging.Queue;
using NSail.Messaging.Runtime.Pipelines;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;

namespace NSail.Telemetry.Tests;

// AddBaseWebApi and nothing else: no app wires telemetry, and no environment branch decides
// whether it is on — the credential does.
public sealed class TelemetryHostTests
{
    [Fact]
    public void A_host_with_no_credential_boots_with_the_whole_thing_inert()
    {
        using var app = Harness.Host(credentialed: false);

        Assert.False(app.Services.GetRequiredService<TelemetryOptions>().IsInForce);
        Assert.Null(app.Services.GetService<TracerProvider>());
    }

    [Fact]
    public void A_host_handed_a_credential_exports()
    {
        using var app = Harness.Host(credentialed: true);

        var options = app.Services.GetRequiredService<TelemetryOptions>();

        Assert.True(options.IsInForce);
        Assert.Equal(Harness.Endpoint, options.Endpoint);
        Assert.Equal(Harness.Credential, options.Authorization);
        Assert.NotNull(app.Services.GetService<TracerProvider>());
    }

    [Fact]
    public void Half_a_credential_refuses_to_start_outside_Development()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Production });

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Telemetry:Endpoint"] = Harness.Endpoint,
        });

        var refusal = Assert.Throws<InvalidOperationException>(() => builder.AddBaseWebApi());

        Assert.Contains("half configured", refusal.Message);
    }

    [Fact]
    public async Task Half_a_credential_in_Development_starts_and_warns()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = Environments.Development });
        var lines = new LineSink();

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Telemetry:Authorization"] = Harness.Credential,
        });

        builder.AddBaseWebApi();
        builder.Logging.AddProvider(lines);

        await using var app = builder.Build();

        await app.StartAsync();
        await app.StopAsync();

        Assert.Contains(lines.Warnings, line => line.Contains("Telemetry:Endpoint"));
    }

    sealed class LineSink : ILoggerProvider, ILogger
    {
        public List<string> Warnings { get; } = [];

        public ILogger CreateLogger(string categoryName)
        {
            return this;
        }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return null;
        }

        public bool IsEnabled(LogLevel logLevel)
        {
            return true;
        }

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                lock (Warnings)
                {
                    Warnings.Add(formatter(state, exception));
                }
            }
        }

        public void Dispose()
        {
        }
    }

    // The credential is plain configuration: the environment's Telemetry__Authorization reaches
    // it through .NET's own sources, with nothing of the Stack's reading a variable.
    [Fact]
    public void The_environment_hands_the_credential_as_plain_configuration()
    {
        const string key = "Telemetry__Authorization";
        var previous = Environment.GetEnvironmentVariable(key);
        Environment.SetEnvironmentVariable(key, Harness.Credential);
        try
        {
            var builder = WebApplication.CreateBuilder();

            Assert.Equal(Harness.Credential, builder.Configuration.Load<TelemetryOptions>().Authorization);
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, previous);
        }
    }

    // The read side hangs off its own credential, and this is the branch AC4's structural half
    // stands on: an install handed none resolves NO reader, so the door that would have used
    // one says it cannot answer. Registered instead, its SearchUri() would throw
    // ArgumentException on a missing endpoint, which is not a sentence anybody can read.
    [Fact]
    public void A_host_with_neither_read_endpoint_nor_read_credential_resolves_no_failure_log()
    {
        using var app = Harness.Host(credentialed: true);

        Assert.False(app.Services.GetRequiredService<TelemetryOptions>().CanSearch);
        Assert.Null(app.Services.GetService<IFailureLog>());
    }

    // The span is registered either way: an ActivitySource nobody listens to costs nothing,
    // and a pipeline that changed shape with the configuration would be the environment
    // branch baseservices.md forbids, wearing a different hat.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_mediator_span_is_registered_whatever_the_configuration_says(bool credentialed)
    {
        using var app = Harness.Host(credentialed);

        using var scope = app.Services.CreateScope();

        Assert.Contains(
            scope.ServiceProvider.GetServices<IInterceptor<ArchivePatient>>(),
            interceptor => interceptor is TelemetryInterceptor<ArchivePatient>);

        Assert.Contains(
            scope.ServiceProvider.GetServices<IInterceptor<CreatePatient, Guid>>(),
            interceptor => interceptor is TelemetryInterceptor<CreatePatient, Guid>);
    }

    // A module this one cannot reference names its meter at the composition that has both, and
    // that name is the whole of the subscription — nothing else in the pipeline would say it had
    // been dropped. Measured on an instrument, which reports whether a listener took its meter,
    // and on a meter nobody names, so that "subscribed" is not read off "everything is".
    [Fact]
    public void A_meter_named_at_the_composition_is_subscribed_and_one_nobody_names_is_not()
    {
        using var app = Harness.Host(credentialed: true);

        Assert.NotNull(app.Services.GetService<MeterProvider>());

        using var data = new Meter(TenantPolicies.MeterName);
        using var queue = new Meter(QueueMetrics.MeterName);
        using var unnamed = new Meter("NSail.Telemetry.Tests.Unnamed");

        Assert.True(data.CreateCounter<long>("probe").Enabled);
        Assert.True(queue.CreateCounter<long>("probe").Enabled);
        Assert.False(unnamed.CreateCounter<long>("probe").Enabled);
    }

    // The two meters this module does reference, subscribed by their declaring constants: a
    // dead letter and a deferred item that timed out are both counted and never logged, so an
    // unsubscribed meter is the whole difference between an alert and silence.
    [Fact]
    public void Both_of_the_background_modules_meters_are_subscribed()
    {
        using var app = Harness.Host(credentialed: true);

        Assert.NotNull(app.Services.GetService<MeterProvider>());

        using var jobs = new Meter(BackgroundJobMetrics.MeterName);
        using var deferred = new Meter(DeferredWorkMetrics.MeterName);

        Assert.True(jobs.CreateCounter<long>("probe").Enabled);
        Assert.True(deferred.CreateCounter<long>("probe").Enabled);
    }
}
