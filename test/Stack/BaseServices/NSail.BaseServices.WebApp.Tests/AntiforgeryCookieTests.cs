// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Hosting;

namespace NSail.BaseServices.WebApp.Tests;

/// <summary>Behind a proxy that ends TLS the request can read as http; outside Development the
/// antiforgery cookie carries <c>Secure</c> all the same. Development, where a host may serve
/// plain http to a device on the network, keeps the framework's answer and still issues it.</summary>
public sealed class AntiforgeryCookieTests
{
    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    public async Task Outside_Development_the_antiforgery_cookie_is_secure_whatever_the_scheme(string scheme)
    {
        var cookie = await Issue(Environments.Production, scheme);

        Assert.Contains(cookie.Split(';'), part => part.Trim().Equals("secure", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Development_on_http_still_issues_the_cookie()
    {
        var cookie = await Issue(Environments.Development, "http");

        Assert.StartsWith(".AspNetCore.Antiforgery.", cookie, StringComparison.Ordinal);
    }

    static async Task<string> Issue(string environment, string scheme)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = environment });

        builder.WebHost.UseTestServer();
        builder.AddBaseWebApp();

        // Development validates the container on build, and AddBaseWebApp's message policies
        // reach a SecurityManager only an identity stack registers (ProblemDocumentHost).
        builder.Host.UseDefaultServiceProvider(options =>
        {
            options.ValidateOnBuild = false;
        });

        await using var app = builder.Build();

        app.UseSecureAntiforgeryCookie();
        app.MapGet("/", (IAntiforgery antiforgery, HttpContext context) =>
        {
            antiforgery.GetAndStoreTokens(context);

            return Results.Ok();
        });

        await app.StartAsync();

        using var client = app.GetTestClient();
        using var response = await client.GetAsync(new Uri($"{scheme}://demo.nsail.ar/"));

        await app.StopAsync();

        return Assert.Single(response.Headers.GetValues("Set-Cookie"));
    }
}
