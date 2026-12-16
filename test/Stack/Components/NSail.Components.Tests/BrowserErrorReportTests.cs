// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MudBlazor.Services;
using NSail.BaseServices.Wasm;
using NSail.BaseServices.Wasm.Telemetry;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Context;
using NSail.Messaging.Runtime.Sending;
using NSail.Metadata;
using NSail.Telemetry.Browser;

namespace NSail.Components.Tests;

/// <summary>A component that throws under the layout's boundary, and what the WebAssembly
/// client's telemetry hands the server: the record the crew reads where the person reads
/// "something went wrong". The sink stands where the generated HTTP client stands.</summary>
public sealed class BrowserErrorReportTests : BunitContext
{
    readonly Sink _sink = new();

    public BrowserErrorReportTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton<Mediator>(new CapturingMediator());
        Services.AddSingleton<MessageContextAccessor>();
        Services.AddSingleton(new RouteTable(typeof(HomeTestPage).Assembly, []));

        Services.AddBrowserTelemetry();
        Services.AddScoped<ISender<ReportBrowserErrors>>(_ => _sink);

        AddAuthorization().SetAuthorized("probe");
    }

    [Fact]
    public async Task A_component_that_throws_reaches_the_server_as_a_boundary_error()
    {
        Render<NsErrorBoundary>(p => p
            .Add(x => x.HomePage, typeof(HomeTestPage))
            .Add(x => x.ChildContent, builder =>
            {
                builder.OpenComponent<ThrowingComponent>(0);
                builder.AddAttribute(1, nameof(ThrowingComponent.Throw), true);
                builder.CloseComponent();
            }));

        await Services.GetRequiredService<BrowserErrorQueue>().Flush();

        var report = Assert.Single(_sink.Sent);
        var error = Assert.Single(report.Errors);

        Assert.Equal(BrowserErrorSource.Boundary, error.Source);
        Assert.Equal(BrowserErrorBoundaryLogger.Category, error.Category);
        Assert.NotEmpty(error.Type);
        Assert.NotEqual(Guid.Empty, report.Session);
    }

    [Fact]
    public async Task An_error_log_is_reported_with_its_type_and_never_its_message()
    {
        var logger = Services.GetRequiredService<ILoggerFactory>().CreateLogger("Probe.Contacts");

        logger.LogWarning("Not an error");
        logger.LogError(new InvalidOperationException("Juan Perez 20123456789"), "Saving {Name} failed", "Juan Perez");

        await Services.GetRequiredService<BrowserErrorQueue>().Flush();

        var error = Assert.Single(Assert.Single(_sink.Sent).Errors);

        Assert.Equal(BrowserErrorSource.Log, error.Source);
        Assert.Equal("Probe.Contacts", error.Category);
        Assert.Equal(typeof(InvalidOperationException).FullName, error.Type);
        Assert.DoesNotContain("Juan", error.Stack, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_exports_own_failure_is_not_reported_again()
    {
        _sink.Fail = true;

        Services.GetRequiredService<ILoggerFactory>().CreateLogger("System.Net.Http.HttpClient.Probe")
            .LogError(new HttpRequestException("down"), "Request failed");

        await Services.GetRequiredService<BrowserErrorQueue>().Flush();

        Assert.Empty(_sink.Sent);
        Assert.Equal(0, _sink.Attempts);
    }

    sealed class Sink : ISender<ReportBrowserErrors>
    {
        public List<ReportBrowserErrors> Sent { get; } = [];

        public bool Fail { get; set; }

        public int Attempts { get; private set; }

        public Task Send(ReportBrowserErrors message, CancellationToken cancellationToken)
        {
            Attempts++;

            if (Fail)
            {
                throw new HttpRequestException("down");
            }

            Sent.Add(message);

            return Task.CompletedTask;
        }
    }
}
