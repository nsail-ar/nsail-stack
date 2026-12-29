// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>A sibling tenant's page can post a form with the person's cookie, since
/// <c>SameSite=Lax</c> does not separate subdomains of one site: the gate refuses an unsafe
/// request a cookie authenticated when the browser says another site sent it. The host is the
/// real pipeline with a cookie scheme and a bearer scheme behind a selector, the shape a
/// product's identity composes.</summary>
public sealed class CrossSiteGateTests : IAsyncLifetime
{
    const string Own = "https://demo.nsail.ar";

    WebApplication _app = null!;
    HttpClient _client = null!;
    string _cookie = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();

        builder.WebHost.UseTestServer();
        builder.Configuration["Security:TrustedProxies:0"] = "10.0.0.1";
        builder.Configuration["Security:KeyRingCertificate"] = KeyRingCertificates.Shared;
        builder.AddBaseWebApi();

        builder.Services
            .AddAuthentication("Select")
            .AddPolicyScheme("Select", null, options =>
            {
                options.ForwardDefaultSelector = context => context.Request.Headers.Authorization.Count > 0 ? "Bearer" : CookieAuthenticationDefaults.AuthenticationScheme;
            })
            .AddCookie()
            .AddScheme<AuthenticationSchemeOptions, BearerHandler>("Bearer", null);

        _app = builder.Build();
        _app.UseBaseWebApi();

        _app.MapGet("/sign-in", async (HttpContext context) =>
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "ana")], CookieAuthenticationDefaults.AuthenticationScheme);

            await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
        });
        _app.MapPost("/command", (HttpContext context) => Results.Text(context.User.Identity?.IsAuthenticated == true ? "authenticated" : "anonymous"));
        _app.MapDelete("/command", () => Results.Ok());

        await _app.StartAsync();

        _client = _app.GetTestClient();

        using var signedIn = await _client.GetAsync(new Uri($"{Own}/sign-in"));

        _cookie = signedIn.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();

        await _app.StopAsync();
        await _app.DisposeAsync();
    }

    [Theory]
    [InlineData("same-site")]
    [InlineData("cross-site")]
    public async Task A_cookie_post_another_site_sent_is_403(string site)
    {
        using var response = await Send(HttpMethod.Post, cookie: true, site: site);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("same-site, same-site")]
    [InlineData("same-origin, same-origin")]
    public async Task A_fetch_site_written_twice_is_403(string site)
    {
        using var response = await Send(HttpMethod.Post, cookie: true, site: site);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("https://lumina.nsail.ar")]
    [InlineData("http://demo.nsail.ar")]
    [InlineData("null")]
    public async Task With_no_fetch_metadata_a_foreign_origin_is_403(string origin)
    {
        using var response = await Send(HttpMethod.Post, cookie: true, origin: origin);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_cookie_delete_another_site_sent_is_403()
    {
        using var response = await Send(HttpMethod.Delete, cookie: true, site: "cross-site");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData("same-origin", null)]
    [InlineData("none", null)]
    [InlineData(null, Own)]
    [InlineData(null, "https://demo.nsail.ar:443")]
    [InlineData(null, null)]
    public async Task A_cookie_post_from_its_own_origin_or_from_no_browser_passes(string? site, string? origin)
    {
        using var response = await Send(HttpMethod.Post, cookie: true, site: site, origin: origin);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("authenticated", await response.Content.ReadAsStringAsync());
    }

    // Apple's sign-in callback is a cross-site form_post, and Lax keeps the cookie off it.
    [Fact]
    public async Task An_anonymous_cross_site_post_passes()
    {
        using var response = await Send(HttpMethod.Post, cookie: false, site: "cross-site");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("anonymous", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_bearer_cross_site_post_passes()
    {
        using var response = await Send(HttpMethod.Post, cookie: true, site: "cross-site", bearer: true);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("authenticated", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_cross_site_read_passes()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"{Own}/sign-in"));

        request.Headers.Add("Cookie", _cookie);
        request.Headers.Add("Sec-Fetch-Site", "cross-site");

        using var response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    async Task<HttpResponseMessage> Send(HttpMethod method, bool cookie, string? site = null, string? origin = null, bool bearer = false)
    {
        using var request = new HttpRequestMessage(method, new Uri($"{Own}/command"));

        if (cookie)
        {
            request.Headers.Add("Cookie", _cookie);
        }

        if (site is not null)
        {
            request.Headers.Add("Sec-Fetch-Site", site);
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        if (bearer)
        {
            request.Headers.Add("Authorization", "Bearer token");
        }

        return await _client.SendAsync(request);
    }

    sealed class BearerHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public BearerHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder)
        {
        }

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, "service")], Scheme.Name);

            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name)));
        }
    }
}
