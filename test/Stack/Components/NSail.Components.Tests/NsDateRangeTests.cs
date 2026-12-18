// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A Desde/Hasta pair cannot silently invert (nsail#5754): the report would answer an
/// empty list for a range nobody meant, so the later field refuses a day before the earlier one
/// under itself, whichever of the two moved last.</summary>
public sealed class NsDateRangeTests : BunitContext, IAsyncLifetime
{
    CultureInfo? _originalCulture;
    CultureInfo? _originalUICulture;

    public NsDateRangeTests()
    {
        Services.AddMudServices();
        Services.AddScoped<IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog(
        [
            new TwoLanguageStrings("Common.DateLetters", "dmy", "dma"),
            new TwoLanguageStrings("Problems.UnreadableDate", "This is not a date — write it as {shape}", "Esto no es una fecha — escribila como {shape}"),
            new TwoLanguageStrings("Problems.NotBefore", "Cannot be earlier than {than}", "No puede ser anterior a {than}")
        ]));
        Services.AddSingleton(new LanguageProvider { Current = "es" });
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        JSInterop.Mode = JSRuntimeMode.Loose;

        _originalCulture = CultureInfo.CurrentCulture;
        _originalUICulture = CultureInfo.CurrentUICulture;

        var culture = RegionCulture.For(new LanguageProvider { Current = "es" });
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }

    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        CultureInfo.CurrentCulture = _originalCulture!;
        CultureInfo.CurrentUICulture = _originalUICulture!;

        await DisposeAsync();
    }

    static Task Type(IRenderedComponent<DateRangeHost> cut, int field, string text)
    {
        return cut.InvokeAsync(() => cut.FindComponents<NsDateField<DateOnly?>>()[field].Find("input").Change(text));
    }

    [Fact]
    public async Task A_Hasta_before_Desde_reads_a_refusal_under_Hasta()
    {
        var cut = Render<DateRangeHost>(p => p.Add(x => x.From, new DateOnly(2026, 12, 31)));

        await Type(cut, 1, "01/12/2026");

        cut.WaitForAssertion(() => Assert.Contains("No puede ser anterior a Desde", cut.Markup));
    }

    [Fact]
    public async Task A_Hasta_on_or_after_Desde_reads_no_refusal()
    {
        var cut = Render<DateRangeHost>(p => p.Add(x => x.From, new DateOnly(2026, 12, 1)));

        await Type(cut, 1, "01/12/2026");

        cut.WaitForAssertion(() => Assert.Equal(new DateOnly(2026, 12, 1), cut.Instance.To));
        Assert.DoesNotContain("No puede ser anterior", cut.Markup);
    }

    [Fact]
    public async Task A_Desde_moved_past_Hasta_refuses_under_Hasta()
    {
        var cut = Render<DateRangeHost>(p => p
            .Add(x => x.From, new DateOnly(2026, 12, 1))
            .Add(x => x.To, new DateOnly(2026, 12, 15)));

        Assert.DoesNotContain("No puede ser anterior", cut.Markup);

        await Type(cut, 0, "31/12/2026");

        cut.WaitForAssertion(() => Assert.Contains("No puede ser anterior a Desde", cut.Markup));
    }
}
