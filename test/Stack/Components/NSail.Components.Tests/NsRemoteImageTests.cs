// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>Retires the sign-in page's inline-JS onerror hack: an &lt;img&gt; cannot see the
/// text colour of the page hosting it, so a monochrome SVG logo drawn with currentColor must
/// be inlined to inherit it, while a raster keeps the &lt;img&gt; it always had and a broken
/// route stops rendering anything at all rather than relying on the browser's own error event.
/// The probe verdict caches per service scope, and each bUnit context has its own.</summary>
public sealed class NsRemoteImageTests : BunitContext
{
    static HttpResponseMessage SvgResponse(string markup)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(markup, Encoding.UTF8, "image/svg+xml")
        };
    }

    static HttpResponseMessage RasterResponse()
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent([137, 80, 78, 71])
            {
                Headers = { ContentType = new("image/png") }
            }
        };
    }

    [Fact]
    public void FitsAnInlinedSvgToItsArtworkOnceAfterTheRenderThatInlinesIt()
    {
        JSInterop.SetupVoid("nsapp.fitMark", _ => true);

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
            SvgResponse("<svg viewBox=\"0 0 10 10\"><path d=\"M0 0h10v5H0z\"/></svg>")));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/fit"));

        cut.WaitForState(() => cut.Markup.Contains("<svg", StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Single(JSInterop.Invocations["nsapp.fitMark"]));

        cut.Render();

        Assert.Single(JSInterop.Invocations["nsapp.fitMark"]);
    }

    /// <summary>Another Alt on the same URL is a new svg in the DOM, with its file's viewBox
    /// again: it is fitted once more, and a render with the same Alt is not.</summary>
    [Fact]
    public void FitsTheMarkAgainWhenAltChangesOnTheSameUrl()
    {
        JSInterop.SetupVoid("nsapp.fitMark", _ => true);

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
            SvgResponse("<svg viewBox=\"0 0 10 10\"><path d=\"M0 0h10v5H0z\"/></svg>")));

        var cut = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/test/ns-remote-image/refit")
            .Add(p => p.Alt, "Óptica Centro"));

        cut.WaitForState(() => cut.Markup.Contains("<svg", StringComparison.Ordinal));
        cut.WaitForAssertion(() => Assert.Single(JSInterop.Invocations["nsapp.fitMark"]));

        cut.Render(ps => ps.Add(p => p.Alt, "Óptica Norte"));

        Assert.Equal("Óptica Norte", cut.Find("svg").GetAttribute("aria-label"));
        cut.WaitForAssertion(() => Assert.Equal(2, JSInterop.Invocations["nsapp.fitMark"].Count));

        cut.Render(ps => ps.Add(p => p.Alt, "Óptica Norte"));

        Assert.Equal(2, JSInterop.Invocations["nsapp.fitMark"].Count);
    }

    [Fact]
    public void InlinesNothingExecutableFromAHostileSvg()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
            SvgResponse("<svg viewBox=\"0 0 10 10\" onload=\"x()\"><script>y()</script><image href=\"z\" onerror=\"w()\"/><path d=\"M0 0h10v10H0z\"/></svg>")));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/hostile"));

        cut.WaitForState(() => cut.Markup.Contains("<path", StringComparison.Ordinal));

        Assert.DoesNotContain("onload", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("<image", cut.Markup, StringComparison.Ordinal);
        Assert.DoesNotContain("onerror", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void NeverFitsARasterImage()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(RasterResponse));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/no-fit"));

        cut.WaitForState(() => cut.FindAll("img").Count > 0);

        Assert.Empty(JSInterop.Invocations.Where(i => i.Identifier == "nsapp.fitMark"));
    }

    [Fact]
    public void InlinesAnSvgResponseSoItInheritsCurrentColor()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
            SvgResponse("<svg viewBox=\"0 0 10 10\"><path fill=\"currentColor\" d=\"M0 0h10v10H0z\"/></svg>")));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/svg"));

        cut.WaitForState(() => cut.Markup.Contains("<svg", StringComparison.Ordinal));

        Assert.Contains("fill=\"currentColor\"", cut.Markup);
        Assert.DoesNotContain("<img", cut.Markup);
    }

    /// <summary>AC2: the inlined svg carries Alt as its accessible name, is decorative for
    /// <c>""</c>, and keeps the served markup's own attributes when Alt is unset.</summary>
    [Theory]
    [InlineData("Óptica Centro", "img", "Óptica Centro", null)]
    [InlineData("", null, null, "true")]
    [InlineData(null, "presentation", "Served", null)]
    public void NamesTheInlinedSvgByItsAlt(string? alt, string? role, string? label, string? hidden)
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
            SvgResponse("<svg viewBox=\"0 0 10 10\" role=\"presentation\" aria-label=\"Served\"><path d=\"M0 0h10v10H0z\"/></svg>")));

        var cut = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/test/ns-remote-image/named")
            .Add(p => p.Alt, alt));

        cut.WaitForState(() => cut.Markup.Contains("<svg", StringComparison.Ordinal));

        var svg = cut.Find("svg");

        Assert.Equal(role, svg.GetAttribute("role"));
        Assert.Equal(label, svg.GetAttribute("aria-label"));
        Assert.Equal(hidden, svg.GetAttribute("aria-hidden"));
        Assert.NotNull(svg.QuerySelector("path"));
    }

    /// <summary>K4: the markup is cached once per URL and shared, the name is per instance, so
    /// a decorative instance and a named one of the same URL never trade names.</summary>
    [Fact]
    public void TwoInstancesOfOneUrlEachCarryTheirOwnName()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        var calls = 0;

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
        {
            calls++;

            return SvgResponse("<svg viewBox=\"0 0 10 10\"><path d=\"M0 0h10v10H0z\"/></svg>");
        }));

        var face = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/test/ns-remote-image/two-names")
            .Add(p => p.Alt, ""));

        face.WaitForState(() => face.Markup.Contains("<svg", StringComparison.Ordinal));

        var brand = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/test/ns-remote-image/two-names")
            .Add(p => p.Alt, "Óptica Centro"));

        brand.WaitForState(() => brand.Markup.Contains("<svg", StringComparison.Ordinal));

        face.Render();

        Assert.Equal(1, calls);
        Assert.Equal("true", face.Find("svg").GetAttribute("aria-hidden"));
        Assert.Null(face.Find("svg").GetAttribute("aria-label"));
        Assert.Equal("Óptica Centro", brand.Find("svg").GetAttribute("aria-label"));
        Assert.Equal("img", brand.Find("svg").GetAttribute("role"));
        Assert.Null(brand.Find("svg").GetAttribute("aria-hidden"));
    }

    [Fact]
    public void RendersAnImgForARasterResponse()
    {
        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(RasterResponse));

        var cut = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/test/ns-remote-image/raster")
            .Add(p => p.Alt, "Brand"));

        cut.WaitForState(() => cut.FindAll("img").Count > 0);

        var img = cut.Find("img");

        Assert.Equal("/test/ns-remote-image/raster", img.GetAttribute("src"));
        Assert.Equal("Brand", img.GetAttribute("alt"));
        Assert.DoesNotContain("<svg", cut.Markup);
    }

    [Fact]
    public void RendersNothingWhenTheFetchFails()
    {
        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
            throw new HttpRequestException("simulated network failure")));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/failed"));

        cut.WaitForState(() => cut.Markup.Trim().Length == 0);

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void FetchesAgainOnTheNextRenderAfterATransientFailure()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        var calls = 0;

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
        {
            return ++calls == 1
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : RasterResponse();
        }));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/flaky"));

        cut.WaitForState(() => cut.Markup.Trim().Length == 0);

        cut.Render();

        cut.WaitForState(() => cut.FindAll("img").Count > 0);

        Assert.Equal(2, calls);
    }

    [Fact]
    public void RemembersA404()
    {
        var calls = 0;

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
        {
            calls++;

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/missing"));

        cut.WaitForState(() => cut.Markup.Trim().Length == 0);

        cut.Render();
        cut.Render();

        Assert.Equal(1, calls);
        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void EndsUnavailableOnATimeoutOrAnUnresolvableUrl()
    {
        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
            throw new TaskCanceledException("simulated timeout")));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/timeout"));

        cut.WaitForState(() => cut.Markup.Trim().Length == 0);

        Assert.Empty(cut.Markup.Trim());

        using var other = new BunitContext();

        other.Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
            throw new InvalidOperationException("relative url")));

        var cut2 = other.Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "relative"));

        cut2.WaitForState(() => cut2.Markup.Trim().Length == 0);
    }

    [Fact]
    public async Task ALateFailureOfThePreviousUrlDoesNotHideTheCurrentOne()
    {
        var gate = new TaskCompletionSource();
        var slowEnded = new TaskCompletionSource();

        JSInterop.Mode = JSRuntimeMode.Loose;

        Services.AddSingleton<IHttpClientFactory>(new GatedClientFactory(async path =>
        {
            if (path.EndsWith("/slow"))
            {
                try
                {
                    await gate.Task;

                    throw new TaskCanceledException("simulated timeout");
                }
                finally
                {
                    slowEnded.TrySetResult();
                }
            }

            if (path.EndsWith("/fast"))
            {
                return SvgResponse("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"><path d=\"M0 0h1v1z\"/></svg>");
            }

            throw new InvalidOperationException("unexpected url " + path);
        }));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/slow"));

        cut.Render(ps => ps.Add(p => p.Url, "/test/ns-remote-image/fast"));

        // Inline markup only exists once the fast probe resolved; the optimistic <img> is not it.
        cut.WaitForState(() => cut.Markup.Contains("<svg"));

        gate.SetResult();

        await slowEnded.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // The handler has unwound; only the component's continuation is left, and an absence
        // has nothing to wait on, so this margin is a ceiling on that one hop.
        await Task.Delay(100);

        Assert.Contains("<svg", cut.Markup);
    }

    /// <summary>Answers each request by its path whenever the test's delegate does, so a test
    /// can hold one probe open while the component moves on.</summary>
    sealed class GatedClientFactory(Func<string, Task<HttpResponseMessage>> respond) : IHttpClientFactory
    {
        sealed class Handler(Func<string, Task<HttpResponseMessage>> respond) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return respond(request.RequestUri!.AbsolutePath);
            }
        }

        public HttpClient CreateClient(string name)
        {
            return new HttpClient(new Handler(respond)) { BaseAddress = new Uri("http://localhost/") };
        }
    }

    [Fact]
    public void FetchesOncePerScopeAndNeverSharesAcrossScopes()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;

        var calls = 0;

        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
        {
            calls++;

            return RasterResponse();
        }));

        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/shared"));

        cut.WaitForState(() => cut.FindAll("img").Count > 0);

        cut.Render();

        var second = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/shared"));

        second.WaitForState(() => second.FindAll("img").Count > 0);

        Assert.Equal(1, calls);

        using var tenantB = new BunitContext();

        tenantB.JSInterop.Mode = JSRuntimeMode.Loose;

        var callsB = 0;

        tenantB.Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
        {
            callsB++;

            return RasterResponse();
        }));

        var other = tenantB.Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/shared"));

        other.WaitForState(() => other.FindAll("img").Count > 0);

        Assert.Equal(1, callsB);
    }

    /// <summary>Prerendering has no HTTP transport of its own, so the probe never runs and the
    /// component must not throw or hide -- it stays on the optimistic &lt;img&gt; default,
    /// exactly the branch the sign-in page's prerendered HTML is asserted against on the
    /// live slot.</summary>
    [Fact]
    public void KeepsTheImgFallbackWhenNoHttpTransportIsAvailable()
    {
        var cut = Render<NsRemoteImage>(ps => ps.Add(p => p.Url, "/test/ns-remote-image/no-transport"));

        var img = cut.Find("img");

        Assert.Equal("/test/ns-remote-image/no-transport", img.GetAttribute("src"));
    }

    [Theory]
    [InlineData(true, "/logo-dark")]
    [InlineData(false, "/logo")]
    public void DrawsTheMarkOfTheSchemeThePageIsPaintedIn(bool dark, string expected)
    {
        var scheme = new PageScheme();
        scheme.Set(dark);
        Services.AddSingleton(scheme);

        var cut = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/logo")
            .Add(p => p.DarkUrl, "/logo-dark"));

        Assert.Equal(expected, cut.Find("img").GetAttribute("src"));
        Assert.Empty(cut.FindAll("source"));
    }

    [Fact]
    public void FollowsThePageWhenItsSchemeMoves()
    {
        var scheme = new PageScheme();
        scheme.Set(false);
        Services.AddSingleton(scheme);

        var cut = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/logo")
            .Add(p => p.DarkUrl, "/logo-dark"));

        scheme.Set(true);

        cut.WaitForAssertion(() => Assert.Equal("/logo-dark", cut.Find("img").GetAttribute("src")));
    }

    [Fact]
    public void WithNoSchemeResolvedTheDeviceChoosesBetweenTheTwo()
    {
        Services.AddSingleton(new PageScheme());

        var cut = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/logo")
            .Add(p => p.DarkUrl, "/logo-dark"));

        Assert.Equal("/logo", cut.Find("img").GetAttribute("src"));
        Assert.Equal("/logo-dark", cut.Find("source").GetAttribute("srcset"));
    }

    /// <summary>A server-rendered request disposes its scope before the renderer that holds
    /// the component, so the component's dispose runs against a provider that refuses every
    /// resolution -- and still lets go of the scheme it follows.</summary>
    [Fact]
    public async Task DisposesAfterItsScopeIsGone()
    {
        var scheme = new PageScheme();
        Services.AddSingleton(scheme);

        var cut = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/logo")
            .Add(p => p.DarkUrl, "/logo-dark"));

        var renders = cut.RenderCount;

        await Services.DisposeAsync();

        cut.Instance.Dispose();

        scheme.Set(true);

        // cut.InvokeAsync resolves the renderer from the disposed provider; the context
        // already holds it.
        await Renderer.Dispatcher.InvokeAsync(() => { });

        Assert.Equal(renders, cut.RenderCount);
    }

    [Fact]
    public async Task StopsFollowingTheSchemeOnceDisposed()
    {
        var scheme = new PageScheme();
        Services.AddSingleton(scheme);

        var cut = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/logo")
            .Add(p => p.DarkUrl, "/logo-dark"));

        var renders = cut.RenderCount;

        cut.Instance.Dispose();

        scheme.Set(true);

        await cut.InvokeAsync(() => { });

        Assert.Equal(renders, cut.RenderCount);
        Assert.Equal("/logo", cut.Find("img").GetAttribute("src"));
    }

    /// <summary>The probe's answer can arrive after the scope that asked for it is gone; what
    /// follows the await reads the scheme to decide what is shown, and an SVG answer is then
    /// fitted on the render it causes.</summary>
    [Fact]
    public async Task AProbeThatAnswersAfterItsScopeIsGoneDoesNotThrow()
    {
        var gate = new TaskCompletionSource();
        var answered = new TaskCompletionSource();

        JSInterop.SetupVoid("nsapp.fitMark", _ => true);

        Services.AddSingleton(new PageScheme());
        Services.AddSingleton<IHttpClientFactory>(new GatedClientFactory(async _ =>
        {
            await gate.Task;

            answered.TrySetResult();

            return SvgResponse("<svg viewBox=\"0 0 10 10\"><path d=\"M0 0h10v5H0z\"/></svg>");
        }));

        var cut = Render<NsRemoteImage>(ps => ps
            .Add(p => p.Url, "/logo")
            .Add(p => p.DarkUrl, "/logo-dark"));

        await Services.DisposeAsync();

        gate.SetResult();

        await answered.Task.WaitAsync(TimeSpan.FromSeconds(2));

        // bUnit's WaitFor* resolves a logger from the disposed provider, so the test polls the
        // same reads it asserts, which resolve nothing, under the leash every bUnit wait holds.
        var deadline = DateTime.UtcNow + BunitContext.DefaultWaitTimeout;

        while (!Fitted(cut) && !Renderer.UnhandledException.IsCompleted && DateTime.UtcNow < deadline)
        {
            await Task.Delay(10);
        }

        if (Renderer.UnhandledException.IsCompleted)
        {
            Assert.Fail((await Renderer.UnhandledException).ToString());
        }

        Assert.Contains("<svg", cut.Markup, StringComparison.Ordinal);
        Assert.Single(JSInterop.Invocations["nsapp.fitMark"]);
    }

    bool Fitted(IRenderedComponent<NsRemoteImage> cut)
    {
        return cut.Markup.Contains("<svg", StringComparison.Ordinal)
            && JSInterop.Invocations["nsapp.fitMark"].Count > 0;
    }
}
