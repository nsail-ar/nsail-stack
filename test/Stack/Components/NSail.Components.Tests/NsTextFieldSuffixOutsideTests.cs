// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>A fixed half too long for the box's end (a mail domain) is printed after the box:
/// the typed half stays whole in the box, right-aligned against it, and the input keeps the
/// suffix as its description. A field that does not ask keeps the suffix in the box.</summary>
public sealed class NsTextFieldSuffixOutsideTests : BunitContext, IAsyncLifetime
{
    const string Domain = "@optica-tu-vieja.optical.nsail.ar";

    public NsTextFieldSuffixOutsideTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddStringsFromAssembly(typeof(NsTextField).Assembly);
        Services.GetRequiredService<LanguageProvider>().Current = "es";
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

    IRenderedComponent<NsTextField> Render(bool outside = true, string? value = "info", Action<ComponentParameterCollectionBuilder<NsTextField>>? more = null)
    {
        return Render<NsTextField>(ps =>
        {
            ps.Add(p => p.Label, "Mail principal")
                .Add(p => p.Suffix, Domain)
                .Add(p => p.SuffixOutside, outside)
                .Add(p => p.Value, value);
            more?.Invoke(ps);
        });
    }

    [Fact]
    public void TheSuffixIsPrintedAfterTheBoxAndNotInIt()
    {
        var cut = Render();

        Assert.Empty(cut.FindAll(".mud-input-adornment"));
        Assert.DoesNotContain(Domain, cut.Find(".mud-input-control").TextContent, StringComparison.Ordinal);

        var row = cut.Find(".ns-suffix-row");
        var children = row.Children.ToList();
        Assert.Equal(2, children.Count);
        Assert.Contains("mud-input-control", children[0].ClassList);
        Assert.Equal(Domain, children[1].TextContent);
        Assert.Equal("info", cut.Find("input").GetAttribute("value"));
    }

    /// <summary>bUnit lays nothing out, so what is pinned is the shape the stylesheet's wrapping
    /// row needs, and the rule itself: a row that wraps, seated on the baseline, whose box keeps
    /// a floor it never shrinks under.</summary>
    [Fact]
    public void TheBoxAndTheSuffixShareARowThatWrapsTheSuffixUnderTheBox()
    {
        Assert.NotNull(Render().Find("div.ns-suffix-row > .mud-input-control + .ns-suffix-outside"));

        var css = ReadStylesheet();

        Assert.Contains(".ns-suffix-row {\n    display: flex;\n    flex-wrap: wrap;\n    align-items: baseline;", css, StringComparison.Ordinal);
        Assert.Contains("    flex: 1 1 12rem;\n    min-width: min(12rem, 100%);", css, StringComparison.Ordinal);
    }

    [Fact]
    public void TheTypedTextIsRightAlignedAgainstTheSuffix()
    {
        Assert.Contains("ns-suffix-typed", Render().Find(".mud-input-control").ClassList);
        Assert.Contains(
            ".mud-input-control.ns-suffix-typed input.mud-input-slot.mud-input-root {\n    text-align: end;\n}",
            ReadStylesheet(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void TheInputIsDescribedByTheSuffix()
    {
        var cut = Render();

        var described = cut.Find("input").GetAttribute("aria-describedby");

        Assert.NotNull(described);
        Assert.Equal(Domain, cut.Find($"#{described}").TextContent);
    }

    [Fact]
    public void ARefusalIsDescribedAfterTheSuffix()
    {
        var model = new Mail();
        var context = new EditContext(model);
        var refusals = new ValidationMessageStore(context);
        refusals.Add(() => model.Local, "Falta el mail.");

        var cut = Render<CascadingValue<EditContext>>(ps => ps
            .Add(p => p.Value, context)
            .AddChildContent<NsTextField>(field => field
                .Add(p => p.Label, "Mail principal")
                .Add(p => p.For, () => model.Local)
                .Add(p => p.Suffix, Domain)
                .Add(p => p.SuffixOutside, true)));

        var ids = cut.Find("input").GetAttribute("aria-describedby")!.Split(' ');

        Assert.Equal(2, ids.Length);
        Assert.Equal(Domain, cut.Find($"#{ids[0]}").TextContent);
        Assert.Equal("Falta el mail.", cut.Find($"#{ids[1]}").TextContent);
    }

    [Fact]
    public void AFieldThatDoesNotAskKeepsTheSuffixInTheBox()
    {
        var cut = Render(outside: false);

        Assert.Contains(Domain, cut.Find(".mud-input-adornment-text").TextContent, StringComparison.Ordinal);
        Assert.Empty(cut.FindAll(".ns-suffix-row"));
        Assert.Empty(cut.FindAll(".ns-suffix-typed"));
        Assert.Null(cut.Find("input").GetAttribute("aria-describedby"));
    }

    [Fact]
    public void AnEmptySuffixDrawsNoRow()
    {
        var cut = Render<NsTextField>(ps => ps
            .Add(p => p.Label, "Mail principal")
            .Add(p => p.SuffixOutside, true));

        Assert.Empty(cut.FindAll(".ns-suffix-row"));
        Assert.Empty(cut.FindAll(".ns-suffix-typed"));
    }

    [Fact]
    public async Task TheBoundValueIsWhatWasTypedAndNothingElse()
    {
        var written = new List<string?>();
        var cut = Render(value: null, more: ps => ps
            .Add(p => p.ValueChanged, EventCallback.Factory.Create<string?>(this, written.Add)));

        await cut.InvokeAsync(() => cut.Find("input").Input("info"));

        Assert.Equal("info", Assert.Single(written));
    }

    [Fact]
    public void TheCopyButtonKeepsTheEndSlotBesideASuffixOutside()
    {
        var cut = Render(more: ps => ps.Add(p => p.Copy, true));

        Assert.Equal("Copiar", cut.Find(".mud-input-adornment button").GetAttribute("aria-label"));
        Assert.Equal(Domain, cut.Find(".ns-suffix-outside").TextContent);
    }

    [Fact]
    public void TheKeyHintBoxSitsInTheRowWithTheSuffixAfterIt()
    {
        var cut = Render(value: null, more: ps => ps.Add(p => p.KeyHint, "Enter"));

        Assert.NotNull(cut.Find("div.ns-suffix-row > .ns-search-box + .ns-suffix-outside"));
        Assert.Equal("Enter", cut.Find(".ns-search-key").TextContent);
    }

    [Fact]
    public void TheLabelHelperAndRequiredMarkRenderAsOnAnyField()
    {
        var cut = Render(more: ps => ps
            .Add(p => p.Helper, "La dirección de la organización.")
            .Add(p => p.Required, true));

        Assert.Contains("Mail principal", cut.Find("label").TextContent, StringComparison.Ordinal);
        Assert.True(cut.Find("input").HasAttribute("required"));
        Assert.Equal("La dirección de la organización.", cut.Find(".ns-field-helper").TextContent);
    }

    static string ReadStylesheet()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NSail.sln")))
            {
                return File.ReadAllText(Path.Combine(
                    directory.FullName,
                    "src/Stack/Components/NSail.Components.Mud/wwwroot/ns-mud.css")).Replace("\r\n", "\n", StringComparison.Ordinal);
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException($"NSail.sln was not found above {AppContext.BaseDirectory}.");
    }

    sealed class Mail
    {
        public string? Local { get; set; }
    }
}
