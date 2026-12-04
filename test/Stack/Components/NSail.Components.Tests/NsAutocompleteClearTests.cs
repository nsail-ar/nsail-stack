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
/// same ValueChanged a pick raises and puts the cursor back in the box. Escape with the list
/// closed clears it. The value is decided when the box is left: emptied, it clears; holding a
/// term nobody picked, it reads the held value again. A field nobody may write to has neither the
/// (x) nor the keys. The browser half — ns.js selecting the reading before a Delete, a Backspace
/// or a typed character lands, and the page's Escape yielding to a held lookup — is read from
/// ns.js.</summary>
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

    // The box left as a browser leaves it: the list the focus opened closes, then the blur.
    static async Task Leave(IRenderedComponent<SearchLookupHost> cut)
    {
        await cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Escape" });
        await cut.Find("input").BlurAsync(new FocusEventArgs());
    }

    // What the caller's own render hands back after a change, which is what a held value is.
    void Rebind(IRenderedComponent<SearchLookupHost> cut)
    {
        cut.Render(p => p.Add(x => x.Value, _value));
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

    // Escape on a closed list is the clearing key; on an open one it is the list's, which the
    // vendor closes on the key up.
    [Fact]
    public async Task EscapeWithTheListClosedClearsTheValue()
    {
        var cut = Holding();

        await Key(cut, "Escape");

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value), TimeSpan.FromSeconds(5));

        Assert.Single(_changes);

        Rebind(cut);

        Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty);
    }

    [Fact]
    public async Task EscapeOverTheOpenListLeavesTheValue()
    {
        var cut = Holding();

        await cut.Find("input").FocusAsync(new FocusEventArgs());

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-popover-open")), TimeSpan.FromSeconds(5));

        await Key(cut, "Escape");

        Assert.Equal(Caja.Id, _value);
        Assert.Empty(_changes);
    }

    // Emptying the box decides nothing until the box is left: a hand retyping a term has not
    // un-answered the field halfway.
    [Fact]
    public async Task TheBoxEmptiedClearsTheValueWhenItIsLeft()
    {
        var cut = Holding();

        await cut.Find("input").FocusAsync(new FocusEventArgs());
        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty });

        Assert.Equal(Caja.Id, _value);

        await Leave(cut);

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value), TimeSpan.FromSeconds(5));

        Assert.Single(_changes);

        Rebind(cut);

        Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty);
    }

    // Picking the row the field already holds is an answer: the vendor raises no change for it,
    // and the box it fills is no longer emptied when it is left. The focus comes as the browser's
    // does, with its focusin, or the list closing while the box is still in use reads as the box left
    // (OnOpenChanged). An emptied Lazy box lists nothing once its search answers, so its reader types
    // the row's term to reach it.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task TheHeldRowPickedAgainAfterEmptyingStaysWhenTheBoxIsLeft(bool lazy, bool byEnter)
    {
        var cut = Holding(lazy);

        await cut.Find("input").FocusAsync(new FocusEventArgs());
        await cut.Find("input").FocusInAsync(new FocusEventArgs());
        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty });

        if (lazy)
        {
            await cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Caja" });
        }

        cut.WaitForAssertion(() => Assert.Equal(Caja.DisplayName, Assert.Single(cut.FindAll(".mud-list-item")).TextContent.Trim()), TimeSpan.FromSeconds(5));

        if (byEnter)
        {
            await cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" });
            await cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "ArrowDown" });
            await cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });
            await cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" });
        }
        else
        {
            await cut.Find(".mud-list-item").ClickAsync(new MouseEventArgs());
        }

        await cut.Find("input").BlurAsync(new FocusEventArgs());

        cut.WaitForAssertion(() => Assert.Equal(Caja.DisplayName, cut.Find("input").GetAttribute("value")), TimeSpan.FromSeconds(5));

        Assert.Equal(Caja.Id, _value);
        Assert.Empty(_changes);
    }

    // The vendor leaves a term nobody picked standing in the box; the field gives it the held
    // reading back, and the value never moved.
    [Fact]
    public async Task ATermLeftUnpickedGoesBackToTheHeldValue()
    {
        var cut = Holding();

        await cut.Find("input").FocusAsync(new FocusEventArgs());
        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty });
        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = "zz" });

        await Leave(cut);

        cut.WaitForAssertion(() => Assert.Equal(Caja.DisplayName, cut.Find("input").GetAttribute("value")), TimeSpan.FromSeconds(5));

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

        await Key(cut, "Escape");
        await cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty });
        await Leave(cut);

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
        Assert.Contains(".ns-lookup-keys[data-ns-held], .mud-dialog", script, StringComparison.Ordinal);
    }
}
