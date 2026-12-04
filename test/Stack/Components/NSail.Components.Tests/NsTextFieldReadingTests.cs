// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>A scan box built on the text field says its caller's search is out the way a lookup
/// does: once the read has been out as long as a lookup waits, the house's one spinner stands at
/// the box's end, in the key cap's place, beside a camera button and never over it; when the read
/// ends the end is what it was. A read that ends sooner never shows it.</summary>
public sealed class NsTextFieldReadingTests : BunitContext, IAsyncLifetime
{
    const string Adornment = ".mud-input-adornment-end";
    const string Cap = ".ns-search-key";
    const string CameraButton = ".mud-input-adornment button";
    const string Loading = "Cargando";

    static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    readonly HandWoundClock _clock = new();

    public NsTextFieldReadingTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddStringsFromAssembly(typeof(NsTextField).Assembly);
        Services.AddSingleton<TimeProvider>(_clock);
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    IRenderedComponent<NsTextField> Render(bool reading, string? value = null, bool camera = false)
    {
        Services.GetRequiredService<LanguageProvider>().Current = "es";
        JSInterop.Setup<bool>("nsapp.canScan").SetResult(camera);

        return Render<NsTextField>(ps => ps
            .Add(p => p.Label, "Buscar producto")
            .Add(p => p.KeyHint, "Enter")
            .Add(p => p.Camera, camera)
            .Add(p => p.Value, value)
            .Add(p => p.Reading, reading));
    }

    // The spinner's wait is armed on the render that saw the read go out; the step past it is
    // taken only once it is.
    void Outlast(IRenderedComponent<NsTextField> cut, TimeSpan span)
    {
        cut.WaitForState(() => _clock.Armed > 0, Patience);
        _clock.Advance(span);
    }

    static void Release(IRenderedComponent<NsTextField> cut)
    {
        cut.Render(ps => ps.Add(p => p.Reading, false));
    }

    void ShowsSpinnerAtTheEnd(IRenderedComponent<NsTextField> cut)
    {
        cut.WaitForAssertion(() =>
        {
            var end = Assert.Single(cut.FindAll(Adornment));

            Assert.Contains("ns-spin", end.InnerHtml, StringComparison.Ordinal);
            Assert.Contains("mud-primary-text", end.InnerHtml, StringComparison.Ordinal);
            Assert.Equal(Loading, end.QuerySelector("[aria-label]")?.GetAttribute("aria-label"));
        }, Patience);
        Assert.Empty(cut.FindAll(Cap));
    }

    static void NeverSpins(IRenderedComponent<NsTextField> cut)
    {
        Assert.DoesNotContain("ns-spin", cut.Markup, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEmptyBoxWhoseReadOutlastsTheDelay_ShowsTheSpinnerInTheKeyCapsPlaceAndGivesTheCapBack()
    {
        var cut = Render(reading: true);

        Assert.Single(cut.FindAll(Cap));
        NeverSpins(cut);

        Outlast(cut, SpinnerWait.Delay);

        ShowsSpinnerAtTheEnd(cut);

        Release(cut);

        Assert.Single(cut.FindAll(Cap));
        Assert.Empty(cut.FindAll(Adornment));
        NeverSpins(cut);
    }

    [Fact]
    public void ATypedBoxWhoseReadOutlastsTheDelay_ShowsTheSpinnerAtItsEndAndThenNothing()
    {
        var cut = Render(reading: true, value: "7790070");

        Outlast(cut, SpinnerWait.Delay);

        ShowsSpinnerAtTheEnd(cut);

        Release(cut);

        Assert.Empty(cut.FindAll(Adornment));
        Assert.Empty(cut.FindAll(Cap));
        NeverSpins(cut);
    }

    [Fact]
    public void AReadThatEndsWithinTheDelay_NeverShowsTheSpinner()
    {
        var cut = Render(reading: true);

        Outlast(cut, SpinnerWait.Delay - TimeSpan.FromMilliseconds(1));
        NeverSpins(cut);

        Release(cut);
        _clock.Advance(SpinnerWait.Delay);

        Assert.Equal(0, _clock.Armed);
        NeverSpins(cut);
        Assert.Single(cut.FindAll(Cap));
    }

    [Fact]
    public void ABoxNobodyMarksAsReading_DrawsWhatItDrewBefore()
    {
        var cut = Render(reading: false);

        Assert.Equal(0, _clock.Armed);
        Assert.Single(cut.FindAll(Cap));
        Assert.Empty(cut.FindAll(Adornment));

        cut.Render(ps => ps.Add(p => p.Value, "7790070"));

        Assert.Empty(cut.FindAll(Cap));
        Assert.Empty(cut.FindAll(Adornment));
        NeverSpins(cut);
    }

    [Fact]
    public void ABoxThatScans_KeepsItsNamedCameraButtonWithTheSpinnerBesideIt()
    {
        var cut = Render(reading: true, camera: true);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(CameraButton)), Patience);

        Outlast(cut, SpinnerWait.Delay);

        cut.WaitForAssertion(() =>
        {
            var spinner = Assert.Single(cut.FindAll(".ns-search-reading .ns-search-busy"));

            Assert.Contains("ns-spin", spinner.InnerHtml, StringComparison.Ordinal);
        }, Patience);
        Assert.Empty(cut.FindAll(Cap));

        var camera = Assert.Single(cut.FindAll(CameraButton));

        Assert.Equal("Leer con la cámara", camera.GetAttribute("aria-label"));
        Assert.DoesNotContain("ns-spin", camera.InnerHtml, StringComparison.Ordinal);
    }
}
