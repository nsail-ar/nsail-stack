// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A search box that does not say otherwise waits for the typing to settle: a burst of
/// keystrokes reaches its owner as one value, and instant is the caller's opt-in.</summary>
public sealed class NsSearchFieldDebounceTests : BunitContext
{
    public NsSearchFieldDebounceTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Fact]
    public void Debounce_DefaultsTo300Milliseconds()
    {
        var cut = Render<NsSearchField>();

        Assert.Equal(300, cut.Instance.Debounce);
    }

    [Fact]
    public async Task FiveQuickKeystrokes_SendOneValue()
    {
        var received = new List<string?>();

        var cut = Render<NsSearchField>(parameters => parameters
            .Add(field => field.Value, (string?)null)
            .Add(field => field.ValueChanged, EventCallback.Factory.Create<string?>(this, text => received.Add(text))));

        var input = cut.Find("input");

        foreach (var typed in new[] { "a", "ab", "abc", "abcd", "abcde" })
        {
            await cut.InvokeAsync(() => input.Input(typed));
        }

        Assert.Empty(received);

        await Task.Delay(700);

        Assert.Equal("abcde", Assert.Single(received));
    }

    [Fact]
    public async Task ZeroDebounce_SendsEveryKeystroke()
    {
        var received = new List<string?>();

        var cut = Render<NsSearchField>(parameters => parameters
            .Add(field => field.Debounce, 0)
            .Add(field => field.Value, (string?)null)
            .Add(field => field.ValueChanged, EventCallback.Factory.Create<string?>(this, text => received.Add(text))));

        var input = cut.Find("input");

        await cut.InvokeAsync(() => input.Input("a"));
        await cut.InvokeAsync(() => input.Input("ab"));

        Assert.Equal(["a", "ab"], received);
    }

    /// <summary>A code typed and ended by Enter inside the debounce span is what the commit
    /// carries, for a box that answers OnCommit alone.</summary>
    [Fact]
    public async Task EnterInsideTheDebounce_CommitsTheTypedText()
    {
        var committed = new List<string?>();

        var cut = Render<NsSearchField>(parameters => parameters
            .Add(field => field.Value, (string?)null)
            .Add(field => field.OnCommit, EventCallback.Factory.Create<string?>(this, text => committed.Add(text))));

        var input = cut.Find("input");

        await cut.InvokeAsync(() => input.Input("7791234567890"));
        await cut.InvokeAsync(() => input.KeyDown(Key.Enter));

        Assert.Equal("7791234567890", Assert.Single(committed));
    }
}
