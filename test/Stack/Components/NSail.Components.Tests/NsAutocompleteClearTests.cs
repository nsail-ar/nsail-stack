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

/// <summary>Every lookup clears the same way, and no caller decides it (nsail#4787): the (x)
/// stands while a value is held and never on an empty field; it empties the value, raises the
/// same ValueChanged a pick raises and puts the cursor back in the box. Delete or Backspace on
/// the held reading clears it in one press; the box emptied by any key clears it too. A field
/// nobody may write to has neither the (x) nor the keys. The browser half — ns.js selecting the
/// reading before the key's own deletion or a typed character lands — is read from ns.js.</summary>
public sealed class NsAutocompleteClearTests : BunitContext, IAsyncLifetime
{
    public NsAutocompleteClearTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(NsAutocompleteClearTests).Assembly, []));
        Services.AddScoped<RootSurface>();
        Services.AddScoped<SurfaceHistory>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // MudPopoverProvider resolves a MudBlazor service that is IAsyncDisposable-only, so bUnit's
    // synchronous teardown cannot dispose it (NsLookupCreateEntryTests' own note).
    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    const string Clear = ".mud-autocomplete .mud-input-clear-button";

    static readonly SelectRef Caja = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "Caja en pesos");

    Guid _value;

    readonly List<Guid> _changes = [];

    IRenderedComponent<SearchLookupHost> Mount(bool lazy = true, bool readOnly = false, bool disabled = false)
    {
        return Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, [Caja])
            .Add(x => x.Lazy, lazy)
            .Add(x => x.ReadOnly, readOnly)
            .Add(x => x.Disabled, disabled)
            .Add(x => x.Value, _value)
            .Add(x => x.ValueChanged, value =>
            {
                _value = value;
                _changes.Add(value);
            }));
    }

    IRenderedComponent<SearchLookupHost> Holding(bool lazy = true, bool readOnly = false, bool disabled = false)
    {
        _value = Caja.Id;

        var cut = Mount(lazy, readOnly, disabled);

        cut.WaitForAssertion(() => Assert.Equal(Caja.DisplayName, cut.Find("input").GetAttribute("value")), TimeSpan.FromSeconds(5));

        return cut;
    }

    static Task Key(IRenderedComponent<SearchLookupHost> cut, string key)
    {
        return cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = key });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEmptyLookupDrawsNoClear(bool lazy)
    {
        var cut = Mount(lazy);

        Assert.Empty(cut.FindAll(Clear));
        Assert.Null(cut.Find(".ns-lookup-keys").GetAttribute("data-ns-held"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeldValueDrawsTheClearAndMarksItsReading(bool lazy)
    {
        var cut = Holding(lazy);

        Assert.Single(cut.FindAll(Clear));
        Assert.Equal(Caja.DisplayName, cut.Find(".ns-lookup-keys").GetAttribute("data-ns-held"));
    }

    [Fact]
    public async Task TheClearEmptiesTheValueRaisesTheChangeAndRefocusesTheBox()
    {
        var cut = Holding();

        await cut.Find(Clear).ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value), TimeSpan.FromSeconds(5));

        Assert.Equal([Guid.Empty], _changes);
        Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty);
        Assert.Contains(JSInterop.Invocations, invocation => invocation.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));

        cut.Render(p => p.Add(x => x.Value, _value));

        Assert.Empty(cut.FindAll(Clear));
    }

    [Theory]
    [InlineData("Delete")]
    [InlineData("Backspace")]
    public async Task OneDeletingKeyOnTheHeldReadingClearsIt(string key)
    {
        var cut = Holding();

        await Key(cut, key);

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value), TimeSpan.FromSeconds(5));

        Assert.Single(_changes);
        Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty);
    }

    // The browser's own deletion of the reading ns.js selected, or a hand deleting it down to
    // nothing: the box emptied is the answer withdrawn.
    [Fact]
    public async Task TheBoxEmptiedClearsTheValue()
    {
        var cut = Holding();

        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty });

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value), TimeSpan.FromSeconds(5));
    }

    // A term being edited is not the held reading: the key edits it, the value stands.
    [Fact]
    public async Task ADeletingKeyOnATermBeingEditedLeavesTheValue()
    {
        var cut = Holding();

        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Caja en" });

        await Key(cut, "Backspace");

        Assert.Equal(Caja.Id, _value);
        Assert.Empty(_changes);
    }

    // Required changes nothing here: the field clears, and the form is what says the question is
    // unanswered (NsFieldRequiredLiftTests).
    [Fact]
    public async Task ARequiredLookupStillClears()
    {
        _value = Caja.Id;

        var cut = Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, [Caja])
            .Add(x => x.Lazy, true)
            .Add(x => x.Required, true)
            .Add(x => x.Value, _value)
            .Add(x => x.ValueChanged, value => _value = value));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(Clear)), TimeSpan.FromSeconds(5));

        await cut.Find(Clear).ClickAsync(new MouseEventArgs());

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value), TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AFieldNobodyMayWriteToHasNeitherTheClearNorTheKeys(bool readOnly, bool disabled)
    {
        var cut = Holding(readOnly: readOnly, disabled: disabled);

        Assert.Empty(cut.FindAll(Clear));
        Assert.Null(cut.Find(".ns-lookup-keys").GetAttribute("data-ns-held"));

        await Key(cut, "Delete");

        Assert.Equal(Caja.Id, _value);
        Assert.Empty(_changes);
    }

    [Fact]
    public void TheBrowserSelectsTheHeldReadingBeforeTheKeyLands()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "NSail.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        var script = File.ReadAllText(Path.Combine(directory.FullName, "src/Stack/BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js"));

        Assert.Contains(".ns-lookup-keys[data-ns-held]", script, StringComparison.Ordinal);
        Assert.Contains("t.value === held.getAttribute(\"data-ns-held\")", script, StringComparison.Ordinal);
    }
}
