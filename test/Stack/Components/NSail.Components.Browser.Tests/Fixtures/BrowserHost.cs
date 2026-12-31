// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.StaticWebAssets;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Playwright;
using NSail.Messaging.Runtime;

namespace NSail.Components.Browser.Tests.Fixtures;

/// <summary>The components in a real browser: a host on a free port that serves
/// <see cref="BrowserApp"/>, and the Chromium of this project's Playwright pin.</summary>
public sealed class BrowserHost : IAsyncLifetime
{
    // The revision belongs to the pin, so no machine depends on one a hand installed. With it
    // already on disk nothing is downloaded.
    static readonly Lazy<int> Installed = new(() => Microsoft.Playwright.Program.Main(["install", "chromium"]));

    WebApplication _app = null!;
    IPlaywright _playwright = null!;
    IBrowser _browser = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(BrowserHost).Assembly.GetName().Name,
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production,
        });

        // The assets are read where the build's manifest says each package keeps them.
        StaticWebAssetsLoader.UseStaticWebAssets(builder.Environment, builder.Configuration);

        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddRazorComponents().AddInteractiveServerComponents();
        builder.Services.AddAuthorizationCore();
        builder.Services.AddMessaging();
        builder.Services.AddComponentServices();
        builder.Services.AddScoped<INavMenuContributor, FrameMenu>();
        builder.Services.AddRoutesFromAssembly(typeof(BrowserHost).Assembly);
        builder.Services.AddGuidePage<GuidePage>();
        NSail.Localization.Setup.AddLocalization(builder.Services);

        _app = builder.Build();
        _app.UseAntiforgery();
        _app.MapStaticAssets();
        _app.MapRazorComponents<BrowserApp>().AddInteractiveServerRenderMode();

        await _app.StartAsync();

        var exit = Installed.Value;

        if (exit != 0)
        {
            throw new InvalidOperationException($"'playwright install chromium' exited with code {exit}.");
        }

        _playwright = await Playwright.CreateAsync();

        // Scrollbars drawn as a person's browser draws them: a box measured without them hides
        // the one that takes room.
        _browser = await _playwright.Chromium.LaunchAsync(new() { IgnoreDefaultArgs = ["--hide-scrollbars"] });
    }

    /// <summary>A page of its own on <paramref name="address"/>, recording every error the
    /// window reports in <c>window.nsErrors</c>: Playwright's own event leaves out the
    /// ResizeObserver's.</summary>
    public async Task<IPage> Open(string address, int width = 1280, int height = 720, bool deviceDark = false, bool touch = false)
    {
        var context = await _browser.NewContextAsync(new()
        {
            BaseURL = _app.Urls.Single(),
            ViewportSize = new() { Width = width, Height = height },
            ColorScheme = deviceDark ? ColorScheme.Dark : ColorScheme.Light,
            HasTouch = touch,
        });

        await context.AddInitScriptAsync("window.nsErrors = []; window.addEventListener('error', e => window.nsErrors.push(e.message));");

        var page = await context.NewPageAsync();
        await page.GotoAsync(address);

        return page;
    }

    public async Task DisposeAsync()
    {
        if (_browser is not null)
        {
            await _browser.DisposeAsync();
        }

        _playwright?.Dispose();

        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}
