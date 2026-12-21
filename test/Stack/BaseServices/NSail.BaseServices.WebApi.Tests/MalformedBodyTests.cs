// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NSail.Messaging;
using NSail.Messaging.Annotations;
using NSail.Messaging.WebApi;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>A body the caller broke is the caller's: 400 <c>InvalidModel</c>, never 500
/// <c>Unknown</c>. Through the real pipeline, on a message the throttle partitions by a body
/// member, so the throttle reads the broken string before the binder does.</summary>
public sealed class MalformedBodyTests
{
    [Theory]
    [InlineData(new byte[] { (byte)'{', (byte)'"', (byte)'n', (byte)'a', (byte)'m', (byte)'e', (byte)'"', (byte)':', (byte)'"', 0xC3, 0x28, (byte)'"', (byte)'}' })]
    [InlineData(new byte[] { (byte)'{', (byte)'"', (byte)'n', (byte)'a', (byte)'m', (byte)'e', (byte)'"', (byte)':' })]
    public async Task A_body_that_is_not_utf8_json_answers_400_InvalidModel(byte[] body)
    {
        var builder = WebApplication.CreateBuilder();

        builder.WebHost.UseTestServer();
        builder.Configuration["Security:TrustedProxies:0"] = "10.0.0.1";
        builder.Configuration["Security:KeyRingCertificate"] = KeyRingCertificates.Shared;
        builder.AddBaseWebApi();
        builder.Services.AddAuthentication();

        await using var app = builder.Build();

        app.UseBaseWebApi();
        app.MapPost(SignInProbe.Path, (SignInProbe message) => Results.Ok(message.Name))
           .WithMetadata(new MessageEndpointMetadata(typeof(SignInProbe)));

        await app.StartAsync();

        using var client = app.GetTestClient();
        using var content = new ByteArrayContent(body);

        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

        using var response = await client.PostAsync(new Uri($"https://localhost/{SignInProbe.Path}"), content);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("InvalidModel", problem.RootElement.GetProperty("code").GetString());

        await app.StopAsync();
    }
}

[Http(Method.Post, SignInProbe.Path)]
[Throttled(10, Identity = nameof(Name))]
public sealed class SignInProbe : IMessage
{
    public const string Path = "api/probe/sign-in";

    public string? Name { get; set; }
}
