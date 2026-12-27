// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;
using NSail.Harness.Api;
using NSail.Harness.Lanes;
using NSail.Telemetry;
using OpenTelemetry.Metrics;
using Scalar.AspNetCore;

namespace NSail.Harness.Hosting;

// What every harness host is, whatever its project: a Windows service under the SCM, a daemon under
// systemd, a console app anywhere else; machine-local settings read last; a daily log file; the API,
// its reference and the status page. A host is a plain WebApplication that adds this and its
// providers (AddGitHub, AddClaude, ...).
public static class HarnessHost
{
    public static WebApplicationBuilder AddHarness(this WebApplicationBuilder builder)
    {
        // A service starts in system32: its settings are read from where the binary lives, below
        // everything else, whatever the content root turned out to be.
        var home = AppContext.BaseDirectory;
        if (!Path.GetFullPath(builder.Environment.ContentRootPath).TrimEnd('\\', '/').Equals(Path.GetFullPath(home).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
        {
            builder.Configuration.Sources.Insert(0, new JsonConfigurationSource { Path = "appsettings.json", Optional = true, FileProvider = new PhysicalFileProvider(home) });
        }
        builder.Configuration.Sources.Add(new JsonConfigurationSource { Path = "appsettings.Local.json", Optional = true, FileProvider = new PhysicalFileProvider(home) });

        builder.Services.AddWindowsService(o => o.ServiceName = "Harness");
        builder.Services.AddSystemd();
        var early = builder.Configuration.GetSection(HarnessOptions.Section).Get<HarnessOptions>() ?? new HarnessOptions();
        var fileLog = new FileLog(Path.Combine(early.WorkRoot, "logs"));
        builder.Logging.AddProvider(fileLog);
        builder.Services.AddSingleton(fileLog);
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddHarness(builder.Configuration);
        // Logs, traces and metrics to the configured collector once a credential exists
        // (Telemetry:Authorization); with neither it nor an endpoint nothing is sent, with only one the host refuses to start. The harness's own instruments ride along.
        builder.AddTelemetry();
        builder.Services.ConfigureOpenTelemetryMeterProvider(m => m.AddMeter(HarnessMetrics.MeterName));
        builder.Services.AddOpenApi();
        return builder;
    }

    public static WebApplication MapHarness(this WebApplication app)
    {
        // The days a log is kept are the settings' in force, Ops' over the machine's: nothing is swept before they are known.
        var options = app.Services.GetRequiredService<HarnessOptions>();
        app.Services.GetRequiredService<FileLog>().Keep = () => TimeSpan.FromDays(options.LogDays);
        app.MapOpenApi();
        app.MapScalarApiReference();
        app.MapHarnessApi();
        app.MapPages();
        return app;
    }
}
