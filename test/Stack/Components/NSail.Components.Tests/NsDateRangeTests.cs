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

    static string Hasta(IRenderedComponent<DateRangeHost> cut)
    {
        return cut.FindComponents<NsDateField<DateOnly?>>()[1].Markup;
    }

    static DateRangeHost.RangeModel Range(DateOnly? from, DateOnly? to)
    {
        return new DateRangeHost.RangeModel { From = from, To = to };
    }

    [Fact]
    public async Task A_Hasta_before_Desde_reads_a_refusal_under_Hasta_and_holds_the_submit()
    {
        var cut = Render<DateRangeHost>(p => p.Add(x => x.Range, Range(new DateOnly(2026, 12, 31), null)));

        await Type(cut, 1, "01/12/2026");

        cut.WaitForAssertion(() => Assert.Contains("No puede ser anterior a Desde", Hasta(cut)));
        Assert.DoesNotContain("No puede ser anterior", cut.FindComponents<NsDateField<DateOnly?>>()[0].Markup);
        Assert.Equal("01/12/2026", cut.FindComponents<NsDateField<DateOnly?>>()[1].Find("input").GetAttribute("value"));

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.Equal(0, cut.Instance.Submitted);
    }

    [Fact]
    public async Task A_Hasta_on_or_after_Desde_reads_no_refusal_and_submits()
    {
        var model = Range(new DateOnly(2026, 12, 1), null);
        var cut = Render<DateRangeHost>(p => p.Add(x => x.Range, model));

        await Type(cut, 1, "01/12/2026");

        cut.WaitForAssertion(() => Assert.Equal(new DateOnly(2026, 12, 1), model.To));
        Assert.DoesNotContain("No puede ser anterior", cut.Markup);

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        Assert.Equal(1, cut.Instance.Submitted);
    }

    [Fact]
    public async Task A_Desde_moved_past_Hasta_is_held_until_the_form_asks()
    {
        var model = Range(new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 15));
        var cut = Render<DateRangeHost>(p => p.Add(x => x.Range, model));

        await Type(cut, 0, "31/12/2026");

        cut.WaitForAssertion(() => Assert.Equal(new DateOnly(2026, 12, 31), model.From));
        Assert.DoesNotContain("No puede ser anterior", cut.Markup);

        await cut.InvokeAsync(() => cut.Find("form").Submit());

        cut.WaitForAssertion(() => Assert.Contains("No puede ser anterior a Desde", Hasta(cut)));
        Assert.Equal(0, cut.Instance.Submitted);
    }

    [Fact]
    public async Task A_refusal_raised_under_Hasta_is_lifted_when_Desde_is_corrected_before_any_submit()
    {
        var cut = Render<DateRangeHost>(p => p.Add(x => x.Range, Range(new DateOnly(2026, 12, 31), null)));

        await Type(cut, 1, "01/12/2026");
        cut.WaitForAssertion(() => Assert.Contains("No puede ser anterior a Desde", Hasta(cut)));

        await Type(cut, 0, "01/11/2026");

        cut.WaitForAssertion(() => Assert.DoesNotContain("No puede ser anterior", Hasta(cut)));
    }

    [Fact]
    public async Task A_page_opened_on_an_inverted_pair_is_not_greeted_with_a_refusal()
    {
        var cut = Render<DateRangeHost>(p => p.Add(x => x.Range, Range(new DateOnly(2026, 12, 31), new DateOnly(2026, 12, 1))));

        Assert.DoesNotContain("No puede ser anterior", cut.Markup);

        // The vendor's date event is debounced; a refusal that would land, lands inside this.
        await Task.Delay(400);

        Assert.DoesNotContain("No puede ser anterior", cut.Markup);
    }

    [Fact]
    public void Hasta_hands_the_vendor_Desde_as_its_first_day()
    {
        var cut = Render<DateRangeHost>(p => p.Add(x => x.Range, Range(new DateOnly(2026, 12, 31), null)));

        Assert.Equal(new DateTime(2026, 12, 31), cut.FindComponents<MudDatePicker>()[1].Instance.MinDate);
        Assert.Null(cut.FindComponents<MudDatePicker>()[0].Instance.MinDate);
    }

    [Fact]
    public void Hasta_with_no_Desde_keeps_an_unbounded_calendar()
    {
        var cut = Render<DateRangeHost>(p => p.Add(x => x.Range, Range(null, null)));

        Assert.Null(cut.FindComponents<MudDatePicker>()[1].Instance.MinDate);
    }
}
