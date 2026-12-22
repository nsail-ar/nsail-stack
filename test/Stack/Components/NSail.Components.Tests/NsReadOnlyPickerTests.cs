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

    // Two boxes, and the at-rest look hangs off the mark (ns-mud.css): a time box without it
    // lights on focus like one that takes typing.
    static IEnumerable<string?> BoxMarks<T>(IRenderedComponent<T> cut) where T : IComponent
    {
        return cut.FindAll("input").Select(input => input.GetAttribute("aria-readonly"));
    }

    [Fact]
    public void ADateTimeMarksBothBoxesReadOnlyOnItsOwnFlag()
    {
        var cut = Render<DateTimeValueHost>(p => p
            .Add(x => x.Value, new DateTime(2026, 12, 23, 15, 30, 0))
            .Add(x => x.ReadOnly, true));

        Assert.Equal(["true", "true"], BoxMarks(cut));
    }

    [Fact]
    public void ADateTimeMarksBothBoxesReadOnlyInsideAReadOnlyForm()
    {
        var model = new RefusedDateModel { Start = new DateTime(2026, 12, 23, 15, 30, 0) };
        var cut = Render<RefusedDateHost>(p => p.Add(x => x.Model, model).Add(x => x.ReadOnly, true));

        Assert.Equal(["true", "true"], BoxMarks(cut.FindComponent<NsDateTimeField<DateTime>>()));
    }

    [Fact]
    public void AWritableDateTimeMarksNeitherBox()
    {
        var own = Render<DateTimeValueHost>(p => p.Add(x => x.Value, new DateTime(2026, 12, 23, 15, 30, 0)));
        var model = new RefusedDateModel { Start = new DateTime(2026, 12, 23, 15, 30, 0) };
        var form = Render<RefusedDateHost>(p => p.Add(x => x.Model, model));

        Assert.Equal([null, null], BoxMarks(own));
        Assert.Equal([null, null], BoxMarks(form.FindComponent<NsDateTimeField<DateTime>>()));
    }

    [Fact]
    public void ASelectDrawsItsArrowOnlyWhenWritable()
    {
        var writable = Render<NsSelect<string, string>>(p => p.Add(x => x.Items, ["a"]));
        var locked = Render<NsSelect<string, string>>(p => p.Add(x => x.Items, ["a"]).Add(x => x.ReadOnly, true));

        Assert.NotEmpty(writable.FindAll(".mud-input-adornment"));
        Assert.Empty(locked.FindAll(".mud-input-adornment"));
    }

    [Fact]
    public void AColorDrawsItsPaletteOnlyWhenWritable()
    {
        var writable = Render<NsColorField>();
        var locked = Render<NsColorField>(p => p.Add(x => x.ReadOnly, true));

        Assert.NotEmpty(writable.FindAll(".mud-input-adornment"));
        Assert.Empty(locked.FindAll(".mud-input-adornment"));
    }

    [Fact]
    public void TheStylesheetKeepsAReadOnlyFieldAtRestOnFocus()
    {
        var css = HouseStylesheet.Read();
        const string mark = ":has(:is(input, textarea)[aria-readonly=\"true\"]):focus-within";

        Assert.Contains(".mud-input.mud-input-outlined" + mark + " > .mud-input-outlined-border", css);
        Assert.Contains(".mud-input.mud-input-outlined" + mark + " .mud-shrink > .mud-input-outlined-border", css);
        Assert.Contains(".mud-input" + mark + " ~ label.mud-input-label.mud-input-label-inputcontrol", css);

        var rule = css[css.IndexOf(".mud-input.mud-input-outlined" + mark + " > .mud-input-outlined-border", StringComparison.Ordinal)..];
        rule = rule[..rule.IndexOf('}')];
        Assert.Contains("border-color: var(--mud-palette-lines-inputs);", rule);
        Assert.Contains("border-width: 1px;", rule);
    }
}
