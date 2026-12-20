// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NSail.Data;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>Outside Development a host that resolves tenants and has no proxy secret would
/// believe the tenant header from whoever sends it, so it refuses to start. No database: the
/// refusal comes before the pipeline is built.</summary>
public sealed class ProxySecretRefusalTests
{
    [Fact]
    public async Task A_host_that_resolves_tenants_with_no_proxy_secret_refuses_to_start()
    {
        await using var app = Build(Environments.Production, proxySecret: null);

        var refusal = Assert.Throws<InvalidOperationException>(app.UseBaseWebApi);

        Assert.Contains("Tenancy:ProxySecret", refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task With_the_secret_set_the_pipeline_is_built()
    {
        await using var app = Build(Environments.Production, proxySecret: "proxy-secret-for-tests");

        app.UseBaseWebApi();
    }

    [Fact]
    public async Task Development_asks_for_no_secret()
    {
        await using var app = Build(Environments.Development, proxySecret: null, trustedProxy: null);

        app.UseBaseWebApi();
    }

    static WebApplication Build(string environment, string? proxySecret, string? trustedProxy = "10.0.0.1")
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });

        builder.WebHost.UseTestServer();

        if (trustedProxy is not null)
        {
            builder.Configuration["Security:TrustedProxies:0"] = trustedProxy;
            builder.Configuration["Security:KeyRingCertificate"] = KeyRingCertificates.Shared;
        }

        builder.AddBaseWebApi();
        builder.Services.AddAuthentication();
        builder.Services.AddSingleton(new TenancyOptions { Mode = TenancyMode.SingleDb, ProxySecret = proxySecret });

        return builder.Build();
    }
}
