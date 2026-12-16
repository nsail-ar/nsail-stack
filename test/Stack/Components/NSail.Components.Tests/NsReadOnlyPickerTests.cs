// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A read-only picker reads as read-only: no adornment to open anything, and the
/// field's own mark for the muted look.</summary>
public sealed class NsReadOnlyPickerTests : BunitContext, IAsyncLifetime
{
    public NsReadOnlyPickerTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
    }

    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    [Fact]
    public void ADateDrawsItsAdornmentOnlyWhenWritable()
    {
        var writable = Render<NsDateField<DateOnly?>>();
        var locked = Render<NsDateField<DateOnly?>>(p => p.Add(x => x.ReadOnly, true));

        Assert.NotEmpty(writable.FindAll(".mud-input-adornment"));
        Assert.Empty(locked.FindAll(".mud-input-adornment"));
        Assert.Empty(locked.FindAll(".mud-input-adornment button"));
    }

    [Fact]
    public void ATimeDrawsItsAdornmentOnlyWhenWritable()
    {
        var writable = Render<NsTimeField<TimeOnly?>>();
        var locked = Render<NsTimeField<TimeOnly?>>(p => p.Add(x => x.ReadOnly, true));

        Assert.NotEmpty(writable.FindAll(".mud-input-adornment"));
        Assert.Empty(locked.FindAll(".mud-input-adornment"));
    }

    [Fact]
    public void ASelectDrawsItsArrowOnlyWhenWritable()
    {
        var writable = Render<NsSelect<string, string>>(p => p.Add(x => x.Items, ["a"]));
        var locked = Render<NsSelect<string, string>>(p => p.Add(x => x.Items, ["a"]).Add(x => x.ReadOnly, true));

        Assert.NotEmpty(writable.FindAll(".mud-input-adornment"));
        Assert.Empty(locked.FindAll(".mud-input-adornment"));
    }
}
