// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSail.Security;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>The browser's error report is reachable by a page that has no session — the error
/// splash and the sign-in page both fail before one exists — so the Stack's own built-in policy
/// admits it with security enforcement on, and the ceiling stands in front of it.</summary>
public sealed class BrowserErrorDoorTests
{
    const string Route = "https://localhost/api/telemetry/browser-errors";

    [Fact]
    public async Task An_anonymous_page_reports_an_error_through_the_gate()
    {
        await using var app = await Host();
        using var client = app.GetTestClient();

        using var response = await client.PostAsJsonAsync(Route, Body());

        Assert.True(response.IsSuccessStatusCode, $"answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
    }

    [Fact]
    public async Task A_body_past_the_declared_bounds_is_refused_before_it_is_logged()
    {
        await using var app = await Host();
        using var client = app.GetTestClient();

        var errors = Enumerable.Range(0, 21).Select(_ => new { source = "Window", category = "Script", type = "TypeError", stack = "" });

        using var response = await client.PostAsJsonAsync(Route, new { session = Guid.NewGuid(), page = "/", errors });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task One_address_is_held_to_the_messages_ceiling()
    {
        await using var app = await Host();
        using var client = app.GetTestClient();

        HttpStatusCode last = default;

        for (var sent = 0; sent < 61; sent++)
        {
            using var response = await client.PostAsJsonAsync(Route, Body());

            last = response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, last);
    }

    static object Body()
    {
        return new
        {
            session = Guid.NewGuid(),
            page = "https://localhost/contacts",
            errors = new[] { new { source = "Window", category = "Script", type = "TypeError", stack = "at render (https://localhost/app.js:1:2)" } },
        };
    }

    static async Task<WebApplication> Host()
    {
        var builder = WebApplication.CreateBuilder();

        builder.WebHost.UseTestServer();
        builder.Configuration["Security:TrustedProxies:0"] = "10.0.0.1";
        builder.Configuration["Security:KeyRingCertificate"] = KeyRingCertificates.Shared;

        builder.AddBaseWebApi();
        builder.Services.AddAuthentication();
        builder.Services.AddSecurityEnforcement();
        builder.Services.AcceptPermissiveProviders();

        var app = builder.Build();

        app.UseBaseWebApi();

        await app.StartAsync();

        return app;
    }
}
