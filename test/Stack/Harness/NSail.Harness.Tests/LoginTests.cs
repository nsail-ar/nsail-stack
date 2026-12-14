// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSail.Harness.Api;
using NSail.Harness.Hosting;

namespace NSail.Harness.Tests;

public class LoginTests
{
    const string Control = "control-secret";

    [Fact]
    public async Task Repeated_bad_logins_answer_429_and_then_refuse_the_right_token_too()
    {
        await using var app = await Host();
        using var client = app.GetTestClient();

        for (var failure = 0; failure < LoginThrottle.FailuresPerMinute; failure++)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, "wrong")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(client, "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Login(client, Control)).StatusCode);
    }

    [Fact]
    public async Task The_right_token_before_the_ceiling_signs_in()
    {
        await using var app = await Host();
        using var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await Login(client, "wrong")).StatusCode);
        var answer = await Login(client, Control);

        Assert.Equal(HttpStatusCode.Redirect, answer.StatusCode);
        Assert.Equal("/jobs", answer.Headers.Location?.OriginalString);
    }

    static async Task<WebApplication> Host()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(new HarnessOptions { Control = new ControlOptions { Token = Control, LeaseToken = "lease-secret" } });
        var app = builder.Build();
        app.MapLogin();
        await app.StartAsync();
        return app;
    }

    static async Task<HttpResponseMessage> Login(HttpClient client, string token)
    {
        return await client.PostAsync("/login", new FormUrlEncodedContent([new KeyValuePair<string, string>("token", token)]));
    }
}
