// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using NSail.BaseServices.Wasm.Telemetry;
using NSail.Messaging.Http;
using NSail.Telemetry;

namespace NSail.BaseServices.Wasm;

public static class Setup
{
    public static void AddHttpClients(this WebAssemblyHostBuilder builder)
    {
        builder.Services.AddHttpClients(builder.Configuration, new WasmUrlResolver(builder.HostEnvironment));

        builder.Services.AddBrowserTelemetry();
    }

    /// <summary>Reports the errors this browser meets to the server's telemetry: an ILogger
    /// provider at Error and above, and the boundary logger, both through one batching queue
    /// and the generated client of ReportBrowserErrors. It is part of AddHttpClients, because
    /// a client that has an origin to talk to has somewhere to say what went wrong.</summary>
    public static IServiceCollection AddBrowserTelemetry(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddTelemetryHttpClients();
        services.TryAddSingleton<BrowserErrorQueue>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, BrowserLoggerProvider>());
        services.Replace(ServiceDescriptor.Singleton<IErrorBoundaryLogger, BrowserErrorBoundaryLogger>());

        return services;
    }
}