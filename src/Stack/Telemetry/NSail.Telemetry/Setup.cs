// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NSail.Background;
using NSail.Configuration;
using NSail.Localization;
using NSail.Messaging.Runtime.Pipelines;
using NSail.Metadata;
using NSail.Security;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Logs;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace NSail.Telemetry;

public static class Setup
{
    const string Namespace = "nsail";

    // .NET 10 ships Blazor's own instrumentation — aspnetcore.components.* spans and
    // instruments on these three names — so there is no package to add for it, only a
    // subscription. They cost nothing on a host that renders no component: a source
    // nothing emits on produces nothing.
    static readonly string[] _blazor =
    [
        "Microsoft.AspNetCore.Components",
        "Microsoft.AspNetCore.Components.Lifecycle",
        "Microsoft.AspNetCore.Components.Server.Circuits",
    ];

    /// <summary>Traces, metrics and logs for a server host, on one resource so a request's
    /// logs carry the trace's own traceId. The Mediator span is registered whatever the
    /// configuration says — an ActivitySource nobody listens to allocates nothing — and the
    /// exporter is registered only once a credential exists, so an install with none
    /// collects nothing and sends nothing. Reading the spans BACK is its own credential and
    /// its own registration (<see cref="IFailureLog"/>).
    ///
    /// <para><paramref name="meters"/> are meters of modules this one does not reference,
    /// named by the constant that declares them: a module whose arrow cannot point here says
    /// its meter's name at the composition that has both (NSail.Data's tenant wall).</para></summary>
    public static void AddTelemetry(this WebApplicationBuilder builder, params string[] meters)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(meters);

        var options = builder.Configuration.Load<TelemetryOptions>();

        builder.Services.AddMetadata();
        builder.Services.AddSingleton(options);

        builder.Services.AddScoped(typeof(IInterceptor<>), typeof(TelemetryInterceptor<>));
        builder.Services.AddScoped(typeof(IInterceptor<,>), typeof(TelemetryInterceptor<,>));

        // The browser's door. Its policy has no audience: the error splash and a failed sign-in
        // both happen before there is a session to grant anything to.
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<BrowserErrorBudget>();
        builder.Services.AddStringsFromAssembly();
        builder.Services.AddBuiltInPolicy(new Policy
        {
            Name = "Telemetry.Policies.BrowserErrors",
            Messages = ["Telemetry.Browser.ReportBrowserErrors"],
        });
        builder.Services.AddTelemetryServices();
        builder.Services.AddTelemetryPermissions();
        builder.Services.AddTelemetryEndpoints();
        builder.Services.AddTelemetryInProcessClients();

        // The reader hangs off its own credential, not the exporter's: an install may post
        // telemetry to a store it is not allowed to query back, and a door that would have
        // read it finds no IFailureLog and says so in its own words.
        if (options.CanSearch)
        {
            builder.Services.AddHttpClient<IFailureLog, OpenObserveFailureLog>();
        }

        // A cell that names a collector and no key (or the reverse) would boot healthy and
        // send nothing: outside Development it does not boot, since a cell without telemetry
        // is not up; in Development it says so once the host has a logger.
        if (options.IsHalf)
        {
            if (!builder.Environment.IsDevelopment())
            {
                throw new InvalidOperationException(
                    "Telemetry is half configured: exactly one of Telemetry:Endpoint and Telemetry:Authorization is set. Set both, or neither to run without telemetry.");
            }

            builder.Services.AddHostedService<HalfCredentialWarning>();
        }

        if (!options.IsInForce)
        {
            return;
        }

        builder.Services.AddHostedService<ExporterWatch>();

        var resource = Describe(builder, options);

        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.SetResourceBuilder(resource);
            logging.AddProcessor(new LogScrubber());
            logging.AddOtlpExporter(exporter => Export(exporter, options, "logs"));
        });

        builder.Services.AddOpenTelemetry()
            .WithTracing(tracing =>
            {
                tracing.SetResourceBuilder(resource);

                // Sampling is a number in the section, never a branch on the environment:
                // an install that wants everything and one that wants a tenth run the same
                // pipeline. ParentBased so a sampled caller's nested spans survive the roll.
                tracing.SetSampler(new ParentBasedSampler(new TraceIdRatioBasedSampler(options.SamplingRatio)));

                tracing.AddSource(MessageSpan.SourceName);
                tracing.AddSource(_blazor);

                // The names composition passed are meters; a module that also traces (the
                // queue's delivery span) declares one constant for both.
                tracing.AddSource(meters);
                tracing.AddAspNetCoreInstrumentation();
                tracing.AddHttpClientInstrumentation();

                // No options lambda: the parameter values the package can capture sit behind
                // an OTEL_DOTNET_EXPERIMENTAL_* variable nobody sets. What keeps them, and a
                // statement's string literals, out of a span is the Scrubber below, which owes
                // the vendor nothing.
                tracing.AddEntityFrameworkCoreInstrumentation();

                tracing.AddProcessor(new Scrubber());
                tracing.AddOtlpExporter(exporter => Export(exporter, options, "traces"));
            })
            .WithMetrics(metrics =>
            {
                metrics.SetResourceBuilder(resource);
                metrics.AddAspNetCoreInstrumentation();
                metrics.AddHttpClientInstrumentation();
                metrics.AddMeter(_blazor);

                // The background runner's own three instruments, and the deferred runner's own
                // meter beside them. A metric and not either runner's log lines, because
                // LogScrubber drops every string attribute at this same seam: the line that
                // names the job would arrive with the job cut out of it, and an alert has to
                // name what broke.
                metrics.AddMeter(BackgroundJobMetrics.MeterName);
                metrics.AddMeter(DeferredWorkMetrics.MeterName);

                metrics.AddMeter(meters);

                metrics.AddOtlpExporter(exporter => Export(exporter, options, "metrics"));
            });
    }

    // The four attributes are the backend's own filters, so they are not free to invent.
    // InstanceId is deliberately not among them: it authenticates nothing and identifies
    // nothing the tenant attribute does not.
    static ResourceBuilder Describe(WebApplicationBuilder builder, TelemetryOptions options)
    {
        return ResourceBuilder.CreateDefault()
            .AddService(options.ServiceFor(builder.Environment.ApplicationName), serviceNamespace: Namespace)
            .AddAttributes(
            [
                new KeyValuePair<string, object>("deployment.environment", builder.Environment.EnvironmentName),
                new KeyValuePair<string, object>("nsail.tenant", options.TenantOrHost()),
            ]);
    }

    static void Export(OtlpExporterOptions exporter, TelemetryOptions options, string signal)
    {
        exporter.Endpoint = options.EndpointFor(signal);
        exporter.Protocol = OtlpExportProtocol.HttpProtobuf;

        // The variable holds the finished header value, scheme included. Composing one here
        // would mean this code knows how the collector authenticates, and the day it stops
        // being Basic the seam would be a code change instead of a deploy variable.
        exporter.Headers = $"Authorization={options.Authorization}";
    }
}
