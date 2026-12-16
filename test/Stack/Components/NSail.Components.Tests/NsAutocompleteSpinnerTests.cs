// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;
using Xunit;

namespace NSail.Components.Tests;

/// <summary>A lookup that is reading says so at its end with the house's one spinner
/// (NsIcons.Progress), in place of the mark the end holds: the chevron's own glyph on a browsed
/// lookup, the drawn glyph on a Lazy one. Once the answer lands the usual mark is back.</summary>
public sealed class NsAutocompleteSpinnerTests : BunitContext, IAsyncLifetime
{
    public NsAutocompleteSpinnerTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([new FixedStrings(new Dictionary<string, string>
        {
            ["Common.ShowOptions"] = ShowOptions,
            ["Common.Loading"] = Loading,
        })]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(NsAutocompleteSpinnerTests).Assembly, []));
        Services.AddScoped<RootSurface>();
        Services.AddScoped<SurfaceHistory>();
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

    const string ShowOptions = "Show options";

    const string Loading = "Loading";

    const string Adornment = ".mud-autocomplete .mud-input-adornment-icon-button";

    [Fact]
    public async Task ALazyLookupWhoseSearchIsOut_DrawsTheSpinnerAndDropsItWhenTheAnswerLands()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cut = Render<SearchLookupHost>(ps => ps
            .Add(p => p.Lazy, true)
            .Add(p => p.Gate, term => string.IsNullOrWhiteSpace(term) ? Task.CompletedTask : held.Task));

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "caja" }));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-lookup-busy")));

        held.SetResult();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".ns-lookup-busy")));
        Assert.Single(cut.FindAll(".ns-lookup-lazy"));
    }

    [Fact]
    public async Task ABrowsedLookupWhoseSearchIsOut_TurnsItsChevronIntoTheSpinnerAndBack()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cut = Render<SearchLookupHost>(ps => ps
            .Add(p => p.Lazy, false)
            .Add(p => p.Gate, term => string.IsNullOrWhiteSpace(term) ? Task.CompletedTask : held.Task));

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "caja" }));

        cut.WaitForAssertion(() =>
        {
            var adornment = Assert.Single(cut.FindAll(Adornment));

            Assert.Contains("ns-spin", adornment.InnerHtml, StringComparison.Ordinal);
            Assert.Equal(Loading, adornment.GetAttribute("aria-label"));
        });

        held.SetResult();

        cut.WaitForAssertion(() =>
        {
            var adornment = Assert.Single(cut.FindAll(Adornment));

            Assert.DoesNotContain("ns-spin", adornment.InnerHtml, StringComparison.Ordinal);
            Assert.Equal(ShowOptions, adornment.GetAttribute("aria-label"));
        });
    }

    [Fact]
    public void ABrowsedLookupThatIsReadOnlyStillShowsTheSpinnerWhileItResolvesItsValue()
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var row = new SelectRef(Guid.NewGuid(), "Caja");
        var cut = Render<SearchLookupHost>(ps => ps
            .Add(p => p.Lazy, false)
            .Add(p => p.ReadOnly, true)
            .Add(p => p.Rows, [row])
            .Add(p => p.Value, row.Id)
            .Add(p => p.LoadGate, held.Task));

        cut.WaitForAssertion(() =>
        {
            var adornment = Assert.Single(cut.FindAll(Adornment));

            Assert.Contains("ns-spin", adornment.InnerHtml, StringComparison.Ordinal);
        });

        held.SetResult();

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(Adornment)));
    }
}
