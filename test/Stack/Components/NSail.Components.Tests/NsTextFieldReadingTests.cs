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
/// the box's end, a passive mark in the key mark's place, beside a camera or copy button and never
/// over it; when the read ends the end is what it was. A read that ends sooner never shows it.</summary>
public sealed class NsTextFieldReadingTests : BunitContext, IAsyncLifetime
{
    const string Adornment = ".mud-input-adornment-end";
    const string Cap = ".ns-search-key";
    const string Busy = ".ns-search-busy";
    const string EndButton = ".mud-input-adornment button";
    const string Loading = "Cargando";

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

    IRenderedComponent<NsTextField> Render(bool reading, string? value = null, bool camera = false, bool copy = false, string? keyHint = "Enter")
    {
        Services.GetRequiredService<LanguageProvider>().Current = "es";
        JSInterop.Setup<bool>("nsapp.canScan").SetResult(camera);

        return Render<NsTextField>(ps => ps
            .Add(p => p.Label, "Buscar producto")
            .Add(p => p.KeyHint, keyHint)
            .Add(p => p.Camera, camera)
            .Add(p => p.Copy, copy)
            .Add(p => p.Value, value)
            .Add(p => p.Reading, reading));
    }

    // The spinner's wait is armed on the render that saw the read go out; the step past it is
    // taken only once it is.
    void Outlast(IRenderedComponent<NsTextField> cut, TimeSpan span)
    {
        cut.WaitForState(() => _clock.Armed > 0);
        _clock.Advance(span);
    }

    static void Release(IRenderedComponent<NsTextField> cut)
    {
        cut.Render(ps => ps.Add(p => p.Reading, false));
    }

    // The mark is drawn on the box, never in the vendor's end slot, which is a button: a press on
    // it would answer nothing.
    static void ShowsSpinner(IRenderedComponent<NsTextField> cut)
    {
        cut.WaitForAssertion(() =>
        {
            var spinner = Assert.Single(cut.FindAll($".ns-search-reading > {Busy}"));

            Assert.Contains("ns-spin", spinner.InnerHtml, StringComparison.Ordinal);
            Assert.Equal(Loading, spinner.QuerySelector("title")?.TextContent);
            Assert.Null(spinner.QuerySelector("button"));
        });
        Assert.Empty(cut.FindAll(Cap));
        Assert.All(cut.FindAll(EndButton), button => Assert.DoesNotContain("ns-spin", button.InnerHtml, StringComparison.Ordinal));
    }

    static void NeverSpins(IRenderedComponent<NsTextField> cut)
    {
        Assert.DoesNotContain("ns-spin", cut.Markup, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".ns-search-reading"));
    }

    [Fact]
    public void AnEmptyBoxWhoseReadOutlastsTheDelay_ShowsTheSpinnerInTheKeyCapsPlaceAndGivesTheCapBack()
    {
        var cut = Render(reading: true);

        Assert.Single(cut.FindAll(Cap));
        NeverSpins(cut);

        Outlast(cut, SpinnerWait.Delay);

        ShowsSpinner(cut);
        Assert.Empty(cut.FindAll(Adornment));
        Assert.Empty(cut.FindAll(".ns-search-held"));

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

        ShowsSpinner(cut);
        Assert.Empty(cut.FindAll(Adornment));

        Release(cut);

        Assert.Empty(cut.FindAll(Adornment));
        Assert.Empty(cut.FindAll(Cap));
        NeverSpins(cut);
    }

    [Fact]
    public async Task ABoxDisposedWhileItsReadIsOut_CancelsTheWaitAndNeverRendersAgain()
    {
        var cut = Render(reading: true);

        cut.WaitForState(() => _clock.Armed > 0);
        var renders = cut.RenderCount;

        await DisposeComponentsAsync();

        Assert.Equal(0, _clock.Armed);

        _clock.Advance(SpinnerWait.Delay);

        Assert.Equal(renders, cut.RenderCount);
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
    public void ABoxWhoseCallerNeverPassesReading_IsNotWrapped()
    {
        Services.GetRequiredService<LanguageProvider>().Current = "es";

        var cut = Render<NsTextField>(ps => ps
            .Add(p => p.Label, "Nombre")
            .Add(p => p.Value, "Ana"));

        Assert.Empty(cut.FindAll(".ns-search-box"));
        Assert.Equal(0, _clock.Armed);
    }

    [Fact]
    public void ABoxThatScans_KeepsItsNamedCameraButtonWithTheSpinnerBesideItAndThenItsCap()
    {
        var cut = Render(reading: true, camera: true);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(EndButton)));

        Outlast(cut, SpinnerWait.Delay);

        ShowsSpinner(cut);
        Assert.Single(cut.FindAll(".ns-search-held"));
        Assert.Equal("Leer con la cámara", Assert.Single(cut.FindAll(EndButton)).GetAttribute("aria-label"));

        Release(cut);

        Assert.Single(cut.FindAll(".ns-search-scans > " + Cap));
        Assert.Equal("Leer con la cámara", Assert.Single(cut.FindAll(EndButton)).GetAttribute("aria-label"));
        NeverSpins(cut);
    }

    [Fact]
    public void ABoxThatCopies_KeepsItsLiveCopyButtonWithTheSpinnerBesideIt()
    {
        var cut = Render(reading: true, value: "7790070", copy: true, keyHint: null);

        Outlast(cut, SpinnerWait.Delay);

        ShowsSpinner(cut);
        Assert.Single(cut.FindAll(".ns-search-held"));

        var copy = Assert.Single(cut.FindAll(EndButton));

        Assert.Equal("Copiar", copy.GetAttribute("aria-label"));

        copy.Click();

        cut.WaitForAssertion(() => Assert.Equal("Copiado", cut.Find(EndButton).GetAttribute("aria-label")));
    }
}
