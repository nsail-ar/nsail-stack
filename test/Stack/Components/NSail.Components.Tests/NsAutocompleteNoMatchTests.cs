// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>nsail#5052: a search that answered no rows says so in the open list, quoting the term —
/// a code nothing answers is never a silent box. It is status, not a row: the arrows and Enter
/// never land on it, and the entries still follow it as the list's last rows.</summary>
public sealed class NsAutocompleteNoMatchTests : BunitContext, IAsyncLifetime
{
    const string Line = ".ns-lookup-none";

    static readonly SelectRef[] Shelf =
    [
        new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "7798123456789 Armazón Ray-Ban"),
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Armazón Vulk negro"),
    ];

    static readonly RenderFragment Offer = builder =>
    {
        builder.OpenElement(0, "button");
        builder.AddContent(1, "Teach this code");
        builder.CloseElement();
    };

    readonly ConcurrentDictionary<string, TaskCompletionSource> _gates = new(StringComparer.Ordinal);

    public NsAutocompleteNoMatchTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddStringsFromAssembly(typeof(NsAutocomplete<,>).Assembly);
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton(new RouteTable(typeof(NsAutocompleteNoMatchTests).Assembly, []));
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

    TaskCompletionSource Held(string? term)
    {
        return _gates.GetOrAdd(term ?? string.Empty, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    IRenderedComponent<SearchLookupHost> Mount(string language = "es", RenderFragment? offer = null, bool quickAdd = false)
    {
        Services.GetRequiredService<LanguageProvider>().Current = language;

        return Render<SearchLookupHost>(p =>
        {
            p.Add(x => x.Rows, Shelf)
                .Add(x => x.Lazy, true)
                .Add(x => x.Gate, term => Held(term).Task)
                .Add(x => x.Offer, offer);

            if (quickAdd)
            {
                p.Add(x => x.OnQuickAdd, EventCallback.Factory.Create<QuickAddEventArgs<SelectRef>>(this, _ => { }));
            }
        });
    }

    static async Task Type(IRenderedComponent<SearchLookupHost> cut, string text)
    {
        var input = cut.Find("input");

        await input.FocusAsync(new FocusEventArgs());

        _ = input.InputAsync(new ChangeEventArgs { Value = text });

        cut.WaitForAssertion(() => Assert.Contains(text, cut.Instance.Asked), TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData("es", "Ningún resultado para «7799000004787».")]
    [InlineData("en", "No match for «7799000004787».")]
    public async Task ATermThatAnsweredNoRowsIsSaidInOneLineQuotingIt(string language, string said)
    {
        var cut = Mount(language);

        await Type(cut, "7799000004787");
        Held("7799000004787").TrySetResult();

        cut.WaitForAssertion(() => Assert.Equal(said, cut.Find(Line).TextContent.Trim()), TimeSpan.FromSeconds(5));
        Assert.Empty(cut.FindAll(".mud-list-item"));
    }

    [Fact]
    public async Task AReaderCodeAndEnterThatAnswersNothingSaysSoAndLeavesTheBoxAsItWas()
    {
        var cut = Mount();

        await Type(cut, "7799000004787");

        var entered = cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });

        Held("7799000004787").TrySetResult();

        await entered;

        cut.WaitForAssertion(
            () => Assert.Equal("Ningún resultado para «7799000004787».", cut.Find(Line).TextContent.Trim()),
            TimeSpan.FromSeconds(5));
        Assert.Equal("7799000004787", cut.Find("input").GetAttribute("value"));
    }

    [Fact]
    public async Task AnEmptyBoxSaysNothing()
    {
        var cut = Mount(quickAdd: true);

        await cut.Find("input").FocusAsync(new FocusEventArgs());

        Assert.Empty(cut.FindAll(Line));
    }

    [Fact]
    public async Task ASearchStillOutSaysNothing()
    {
        var cut = Mount();

        await Type(cut, "7799000004787");

        Assert.Empty(cut.FindAll(Line));
    }

    [Fact]
    public async Task ALaterAnswerWithRowsTakesTheLineAway()
    {
        var cut = Mount();

        await Type(cut, "7799000004787");
        Held("7799000004787").TrySetResult();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(Line)), TimeSpan.FromSeconds(5));

        await Type(cut, "Vulk");

        // Retyped and not yet answered: the line no longer quotes a term the box has left.
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(Line)), TimeSpan.FromSeconds(5));

        Held("Vulk").TrySetResult();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-list-item")), TimeSpan.FromSeconds(5));
        Assert.Empty(cut.FindAll(Line));
    }

    [Fact]
    public async Task TheEntriesFollowTheLineAndTheArrowsLandOnThemAlone()
    {
        var cut = Mount(offer: Offer, quickAdd: true);

        await Type(cut, "7799000004787");
        Held("7799000004787").TrySetResult();

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-lookup-offer")), TimeSpan.FromSeconds(5));

        var order = cut.FindAll($"{Line}, .ns-lookup-create").Select(node => node.ClassList.Contains("ns-lookup-none") ? "line" : node.ClassList.Contains("ns-lookup-offer") ? "offer" : "entry");

        Assert.Equal(["line", "entry", "offer"], order);

        await cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });

        var reached = Assert.Single(cut.FindAll(".ns-lookup-create-active"));

        Assert.Contains("ns-lookup-quick-add", reached.InnerHtml, StringComparison.Ordinal);
        Assert.DoesNotContain("ns-lookup-create-active", cut.Find(Line).ClassName, StringComparison.Ordinal);
    }
}
