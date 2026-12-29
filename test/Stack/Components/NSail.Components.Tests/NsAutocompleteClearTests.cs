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

    IRenderedComponent<SearchLookupHost> Mount(bool lazy = true, bool readOnly = false, bool disabled = false, Func<string?, Task>? gate = null)
    {
        return Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, [Caja])
            .Add(x => x.Lazy, lazy)
            .Add(x => x.ReadOnly, readOnly)
            .Add(x => x.Disabled, disabled)
            .Add(x => x.Gate, gate)
            .Add(x => x.Value, _value)
            .Add(x => x.ValueChanged, value =>
            {
                _value = value;
                _changes.Add(value);
            }));
    }

    IRenderedComponent<SearchLookupHost> Holding(bool lazy = true, bool readOnly = false, bool disabled = false, Func<string?, Task>? gate = null)
    {
        _value = Caja.Id;

        var cut = Mount(lazy, readOnly, disabled, gate);

        cut.WaitForAssertion(() => Assert.Equal(Caja.DisplayName, cut.Find("input").GetAttribute("value")));

        return cut;
    }

    static Task Key(IRenderedComponent<SearchLookupHost> cut, string key)
    {
        return cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = key }));
    }

    // The box entered with the focusin a browser raises beside the focus, raised first so no turn
    // falls between the two: a focus alone leaves the field believing the cursor is elsewhere, so
    // the list an empty term closes reads as the box being left, and a loaded runner lets that
    // search answer before the next key.
    static async Task Enter(IRenderedComponent<SearchLookupHost> cut)
    {
        await cut.InvokeAsync(() => cut.Find("input").FocusInAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
    }

    // The box left as a browser leaves it: the list the focus opened closes, then the blur and the
    // focusout.
    static async Task Leave(IRenderedComponent<SearchLookupHost> cut)
    {
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Escape" }));
        await cut.InvokeAsync(() => cut.Find("input").BlurAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").FocusOutAsync(new FocusEventArgs()));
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

        await cut.InvokeAsync(() => cut.Find(Clear).ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value));

        Assert.Equal([Guid.Empty], _changes);
        Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty);
        Assert.Contains(await cut.CallsAsync(JSInterop), invocation => invocation.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));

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

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value));

        Assert.Single(_changes);

        Rebind(cut);

        Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty);
    }

    // A term retyped over the held reading, its search still out: the Escape clears the value, and
    // the answer that lands behind it opens no list over the emptied box (ui/menus.md).
    [Fact]
    public async Task EscapeThatClearsKeepsTheListOfASearchStillOutClosed()
    {
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cut = Holding(gate: _ => answer.Task);

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Caj" }));

        cut.WaitForAssertion(() => Assert.Contains("Caj", cut.Instance.Asked));

        await Key(cut, "Escape");
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Escape" }));

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value));

        answer.TrySetResult();

        await Task.Delay(300);

        Assert.Empty(cut.FindAll(".mud-popover-open"));
    }

    [Fact]
    public async Task EscapeOverTheOpenListLeavesTheValue()
    {
        var cut = Holding();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-popover-open")));

        await Key(cut, "Escape");

        Assert.Equal(Caja.Id, _value);
        Assert.Empty(_changes);
    }

    // An Enter on the list an Escape dismissed is the person asking for it again.
    [Fact]
    public async Task EnterAfterTheEscapeListsAgain()
    {
        var cut = Holding(lazy: false);

        await Enter(cut);

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-popover-open .mud-list-item")));

        await Key(cut, "Escape");
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Escape" }));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-popover-open")));

        await Key(cut, "Enter");
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-popover-open .mud-list-item")));
        Assert.Empty(_changes);
    }

    // Emptying the box decides nothing until the box is left: a hand retyping a term has not
    // un-answered the field halfway. The vendor's interval is wound by hand past the emptying, the
    // pause a hand takes before it leaves: unwound, its search for the empty term could answer
    // after the leave and reopen the list, and the held reading the vendor writes back into an
    // open list is the held row picked again.
    [Fact]
    public async Task TheBoxEmptiedClearsTheValueWhenItIsLeft()
    {
        var clock = new HandWoundClock();

        Services.AddSingleton<TimeProvider>(clock);

        var cut = Holding();

        await Enter(cut);
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty }));

        clock.Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-popover-open")));
        Assert.Equal(Caja.Id, _value);

        await Leave(cut);

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value));

        Assert.Single(_changes);

        Rebind(cut);

        Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty);
    }

    // A click outside leaves the box with its list still open: the blur decides nothing, since a
    // leave toward the list is a row being reached, and the list closing after the focusout is the
    // moment the box is left. The interval is wound past the emptying, as in the case above.
    [Fact]
    public async Task TheBoxEmptiedClearsTheValueWhenItsOpenListClosesAfterTheFocusLeft()
    {
        var clock = new HandWoundClock();

        Services.AddSingleton<TimeProvider>(clock);

        var cut = Holding(lazy: false);

        await Enter(cut);
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty }));

        clock.Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-list-item")));

        await cut.InvokeAsync(() => cut.Find("input").BlurAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").FocusOutAsync(new FocusEventArgs()));

        Assert.Equal(Caja.Id, _value);
        Assert.Single(cut.FindAll(".mud-popover-open"));

        await cut.InvokeAsync(() => cut.Find(".mud-overlay").ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value));

        Assert.Single(_changes);

        Rebind(cut);

        Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty);
    }

    // Picking the row the field already holds is an answer: the vendor raises no change for it,
    // and the box it fills is no longer emptied when it is left. Browsed only: a lazy box emptied
    // lists nothing once the vendor's debounced search answers, so its held row can be picked
    // again only inside that debounce, a window a test cannot hold. The focus comes in and goes out
    // as a browser's does, or the list the empty term closes reads as the box being left.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheHeldRowPickedAgainAfterEmptyingStaysWhenTheBoxIsLeft(bool byEnter)
    {
        var cut = Holding(lazy: false);

        await cut.InvokeAsync(() => cut.Find("input").FocusInAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty }));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-list-item")));

        if (byEnter)
        {
            await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" }));
            await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "ArrowDown" }));
            await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
            await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));
        }
        else
        {
            await cut.InvokeAsync(() => cut.Find(".mud-list-item").ClickAsync(new MouseEventArgs()));
        }

        await cut.InvokeAsync(() => cut.Find("input").BlurAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").FocusOutAsync(new FocusEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(Caja.DisplayName, cut.Find("input").GetAttribute("value")));

        Assert.Equal(Caja.Id, _value);
        Assert.Empty(_changes);
    }

    // The vendor leaves a term nobody picked standing in the box; the field gives it the held
    // reading back, and the value never moved.
    [Fact]
    public async Task ATermLeftUnpickedGoesBackToTheHeldValue()
    {
        var cut = Holding();

        await Enter(cut);
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty }));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "zz" }));

        await Leave(cut);

        cut.WaitForAssertion(() => Assert.Equal(Caja.DisplayName, cut.Find("input").GetAttribute("value")));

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

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(Clear)));

        await cut.InvokeAsync(() => cut.Find(Clear).ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(Guid.Empty, _value));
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
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = string.Empty }));
        await Leave(cut);

        Assert.Equal(Caja.Id, _value);
        Assert.Empty(_changes);
    }

    [Fact]
    public void TheBrowserSelectsTheHeldReadingBeforeTheKeyLands()
    {
        var script = Script();

        Assert.Contains(".ns-lookup-keys[data-ns-held]", script, StringComparison.Ordinal);
        Assert.Contains("t.value === held.getAttribute(\"data-ns-held\")", script, StringComparison.Ordinal);
        Assert.Contains(".ns-lookup-keys[data-ns-held], .mud-dialog", script, StringComparison.Ordinal);
    }

    // A keydown that is a plain Event (autofill's, a password manager's) has no key: the listener
    // lets it pass before it reads the key's length, and a modified, composing or handled key
    // still leaves the box alone.
    [Fact]
    public void AKeydownWithNoKeyPassesTheHeldLookupListener()
    {
        var script = Script();

        var guard = script.IndexOf(
            "if (e.defaultPrevented || e.ctrlKey || e.metaKey || e.altKey || e.isComposing || typeof e.key !== \"string\" || !(t instanceof HTMLInputElement))",
            StringComparison.Ordinal);
        var read = script.IndexOf("e.key !== \"Delete\" && e.key !== \"Backspace\" && e.key.length !== 1", StringComparison.Ordinal);

        Assert.True(guard >= 0);
        Assert.True(read > guard);
    }

    static string Script()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "NSail.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        return File.ReadAllText(Path.Combine(directory.FullName, "src/Stack/BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js"));
    }
}
