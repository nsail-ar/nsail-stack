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

/// <summary>nsail#2337: a reader is a keyboard — it types the whole code and ends it with Enter,
/// in one burst — and a search-first lookup's list is a round trip behind the vendor's own
/// debounce, so that key lands before any search was even asked. The vendor picks the option it
/// is HIGHLIGHTING, which at that instant is nothing, so the code resolved to nothing and the
/// counter was holding a reader that did not work (QA walked it on Stock's Producto filter).
///
/// <para>The vendor's own Enter, measured here before anything was written: once its list has
/// settled it takes the option it highlights — the FIRST one, with no arrow-down, and each arrow
/// moves one down from there. So what is missing is never "Enter picks nothing"; it is the Enter
/// that lands before the list exists.</para>
///
/// <para>So the field answers that one itself, and answers it the way the scan box over the grid
/// does (ProductScanField): one answer is taken, several are left in the list to choose from, and
/// none leaves the text in the box, which is what the caller's own offer quotes, until the next
/// text typed at its end replaces it. The search is gated here rather than timed: what makes it a burst is that the Enter is pressed
/// while the answer is still out, never a sleep.</para></summary>
public sealed class NsAutocompleteReaderEnterTests : BunitContext, IAsyncLifetime
{
    public NsAutocompleteReaderEnterTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(NsAutocompleteReaderEnterTests).Assembly, []));
        Services.AddScoped<RootSurface>();
        Services.AddScoped<SurfaceHistory>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // MudPopoverProvider resolves a MudBlazor service that is IAsyncDisposable-only, so
    // bUnit's synchronous teardown cannot dispose it (NsLookupCreateEntryTests' own note).
    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    static readonly Guid Scanned = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // A shelf in miniature: one article the code names alone, two that a word names together, and
    // a code that names two — the frame and the combo whose own reading quotes it, which is how an
    // exact code comes back as a choice (the search reads the name and the code alike).
    static readonly SelectRef[] Shelf =
    [
        new(Scanned, "7798123456789 Armazón Ray-Ban"),
        new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "Armazón Vulk negro"),
        new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "Armazón Vulk tostado"),
        new(Guid.Parse("44444444-4444-4444-4444-444444444444"), "7798999999999 Armazón Ray-Ban azul"),
        new(Guid.Parse("55555555-5555-5555-5555-555555555555"), "Combo 7798999999999 + estuche"),
    ];

    readonly ConcurrentDictionary<string, TaskCompletionSource> _gates = new(StringComparer.Ordinal);

    Guid _picked;

    Task Gate(string? term)
    {
        return Held(term).Task;
    }

    // Let the search for a term answer, whether or not it has been asked yet: a test that only
    // needs the list ON SCREEN does not care which side of the vendor's interval it is reading.
    void Release(string term)
    {
        Held(term).TrySetResult();
    }

    TaskCompletionSource Held(string? term)
    {
        return _gates
            .GetOrAdd(term ?? string.Empty, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
    }

    IRenderedComponent<SearchLookupHost> Mount()
    {
        return Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, Shelf)
            .Add(x => x.Lazy, true)
            .Add(x => x.Gate, Gate)
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value => _picked = value)));
    }

    // The reader's whole gesture: the code arrives as one text and the Enter is pressed with the
    // search for it still out — nothing has answered, and no arrow has been touched.
    async Task<Task> Burst(IRenderedComponent<SearchLookupHost> cut, string code)
    {
        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        _ = cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = code }));

        cut.WaitForAssertion(() => Assert.Contains(code, cut.Instance.Asked!));

        return cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
    }

    static string[] Options(IRenderedComponent<SearchLookupHost> cut)
    {
        return [.. cut.FindAll(".mud-list-item").Select(item => item.TextContent.Trim())];
    }

    [Fact]
    public async Task AReaderBurstTakesTheSingleAnswerWithNoArrowDown()
    {
        var cut = Mount();

        var entered = await Burst(cut, "7798123456789");

        // Nothing has answered yet, so nothing can have been taken — the state the vendor's own
        // Enter leaves for good.
        Assert.Equal(Guid.Empty, _picked);

        _gates["7798123456789"].TrySetResult();

        await entered;

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));
    }

    [Fact]
    public async Task AReaderBurstThatTakesTheSingleAnswerAsksTheGridToConfirmItsRow()
    {
        var cut = Mount();

        var entered = await Burst(cut, "7798123456789");

        _gates["7798123456789"].TrySetResult();

        await entered;

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));
        cut.WaitForAssertion(() => JSInterop.VerifyInvoke("nsapp.confirmRow", 1));
    }

    [Fact]
    public async Task AReaderBurstThatNamesSeveralArticlesLeavesTheGridsRowAlone()
    {
        var cut = Mount();

        var entered = await Burst(cut, "Vulk");

        Release("Vulk");

        await entered;

        JSInterop.VerifyNotInvoke("nsapp.confirmRow");
    }

    [Fact]
    public async Task AReaderBurstThatNamesNothingLeavesTheGridsRowAlone()
    {
        var cut = Mount();

        var entered = await Burst(cut, "8888888888882");

        _gates["8888888888882"].TrySetResult();

        await entered;

        JSInterop.VerifyNotInvoke("nsapp.confirmRow");
    }

    /// <summary>nsail#3900: the grid leaves every Enter in a searching box to the field, so the
    /// key that finds nothing to resolve — an empty box, one settled on its value — is still the
    /// row's Enter, and the field gives it.</summary>
    [Fact]
    public async Task AnEnterWithNothingToResolveIsTheRowsEnter()
    {
        var cut = Mount();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        JSInterop.VerifyInvoke("nsapp.confirmRow", 1);
        Assert.Equal(Guid.Empty, _picked);
    }

    /// <summary>A settled list takes the Enter on its key up, and the row stays open for the next
    /// one (ui/fields.md): the field does not confirm it.</summary>
    [Fact]
    public async Task ASettledListsEnterLeavesTheGridsRowOpen()
    {
        var cut = Mount();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        _ = cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "7798123456789" }));

        Release("7798123456789");

        cut.WaitForAssertion(() => Assert.Single(Options(cut)));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));

        JSInterop.VerifyNotInvoke("nsapp.confirmRow");
    }

    [Fact]
    public async Task AReaderBurstThatNamesSeveralArticlesTakesNoneAndLeavesTheListOpen()
    {
        var cut = Mount();

        var entered = await Burst(cut, "Vulk");

        Release("Vulk");

        await entered;

        // The choice is the operator's: the key resolved the text and stopped there, and the
        // list the vendor's own search opens for it is what the choosing happens in.
        cut.WaitForAssertion(
            () => Assert.Equal(["Armazón Vulk negro", "Armazón Vulk tostado"], Options(cut)));

        Assert.Equal(Guid.Empty, _picked);
    }

    /// <summary>Enter on a term several articles answer is a choice, and the key that left it
    /// must not also be the vendor's pick of the first row on its key UP: the list stays open, the
    /// arrow walks it from the first row, and Enter takes the one it highlights (nsail#3242).</summary>
    [Fact]
    public async Task EnterOnSeveralAnswersLeavesTheListToWalkByKeyboard()
    {
        var cut = Mount();

        var entered = await Burst(cut, "Vulk");

        Release("Vulk");

        await entered;

        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));

        cut.WaitForAssertion(() => Assert.Equal(2, Options(cut).Length));

        Assert.Equal(Guid.Empty, _picked);
        Assert.Equal("true", cut.Find("input").GetAttribute("aria-expanded"));
        Assert.Equal(["true", "false"], cut.FindAll(".mud-list-item").Select(item => item.GetAttribute("aria-selected")));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" }));

        Assert.Equal(["false", "true"], cut.FindAll(".mud-list-item").Select(item => item.GetAttribute("aria-selected")));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));

        cut.WaitForAssertion(
            () => Assert.Equal(Guid.Parse("33333333-3333-3333-3333-333333333333"), _picked));
    }

    [Fact]
    public async Task AKeyUpThatLandsBeforeTheAnswerStillLeavesTheListToWalk()
    {
        var cut = Mount();

        var entered = await Burst(cut, "Vulk");

        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));

        Release("Vulk");

        await entered;

        cut.WaitForAssertion(() => Assert.Equal(2, Options(cut).Length));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));

        cut.WaitForAssertion(
            () => Assert.Equal(Guid.Parse("33333333-3333-3333-3333-333333333333"), _picked));
    }

    [Fact]
    public async Task AReaderBurstThatNamesNothingLeavesTheBoxAsItWas()
    {
        var cut = Mount();

        var entered = await Burst(cut, "8888888888882");

        _gates["8888888888882"].TrySetResult();

        await entered;

        Assert.Equal(Guid.Empty, _picked);

        // The text is still in the box: it is what the caller's offer and the create entry are
        // about, and a key that emptied it would be a door onto nothing.
        cut.WaitForAssertion(
            () => Assert.Equal("8888888888882", cut.Find("input").GetAttribute("value")));

        Assert.Empty(Options(cut));
    }

    /// <summary>The burst at its earliest, and the state the live reader is actually in: the code
    /// and the Enter arrive inside a fraction of the vendor's own debounce, so the key lands
    /// before any search was ASKED — the field's own is then the first one the box makes. The
    /// interval is wound by hand here, so what makes the key early is a step this case takes and
    /// not how fast the box it runs on happens to be: left to the real clock, a loaded runner let
    /// the interval elapse before the keystroke was dispatched and the burst under test was no
    /// longer a burst (testing.md, ruling 8).</summary>
    [Fact]
    public async Task AnEnterBeforeTheVendorsDebounceAsksTheSearchItself()
    {
        var clock = new HandWoundClock();

        Services.AddSingleton<TimeProvider>(clock);

        var cut = Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, Shelf)
            .Add(x => x.Lazy, true)
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value => _picked = value)));

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "7798123456789" }));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        Assert.Equal(Scanned, _picked);

        // The clock never moved, so the vendor's own search cannot have been asked: the one term
        // ever asked is the one this keystroke resolved itself.
        Assert.Equal(["7798123456789"], cut.Instance.Asked);
    }

    /// <summary>The other half of "one answer is taken": the search is the one the picker already
    /// asks, so a code that also spells other articles is several answers and opens the list
    /// rather than taking the one it reads as an exact match (nsail#2337, ruling 8).</summary>
    [Fact]
    public async Task ACodeThatAlsoSpellsAnotherArticleIsSeveralAnswers()
    {
        var cut = Mount();

        // A whole code, exactly as a reader sends it — and the shelf answers it with the article
        // it belongs to AND the combo whose own reading quotes it.
        var entered = await Burst(cut, "7798999999999");

        _gates["7798999999999"].TrySetResult();

        await entered;

        Assert.Equal(Guid.Empty, _picked);

        cut.WaitForAssertion(
            () => Assert.Equal(["7798999999999 Armazón Ray-Ban azul", "Combo 7798999999999 + estuche"], Options(cut)));
    }

    /// <summary>The burst's own search against the vendor's debounce, which is the race the live
    /// reader runs: the key lands first, so the field asks the search itself — and a tenth of a
    /// second later the vendor asks THE SAME text, which cancels that ask (one Runner, and every
    /// search opens by cancelling what it finds running). A cancelled ask filed no answer, so what
    /// it hands back is the list of an older term: read as this key's answer it takes nothing on
    /// the very code it was resolving, or — in a box used once already — the article of the term
    /// before it. The answer is the one the search that cancelled ours is bringing. The interval
    /// is wound by hand, so the key lands before it by a step this case takes: left to the real
    /// clock, a loaded runner let the vendor ask first, and the key then had a search to wait on
    /// and asked nothing of its own (testing.md, ruling 8).</summary>
    [Fact]
    public async Task AnEnterWhoseOwnSearchTheVendorCancelsReadsTheAnswerThatCancelledIt()
    {
        var clock = new HandWoundClock();

        Services.AddSingleton<TimeProvider>(clock);

        var cut = Mount();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "7798123456789" }));

        var entered = cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        // The clock has not moved, so the one ask out is the key's own.
        cut.WaitForAssertion(() => Assert.Equal(["7798123456789"], cut.Instance.Asked));

        clock.Advance(TimeSpan.FromSeconds(1));

        // The vendor's debounced ask for the same text, over the key's — the ask that cancels it.
        cut.WaitForAssertion(
            () => Assert.Equal(["7798123456789", "7798123456789"], cut.Instance.Asked));

        _gates["7798123456789"].TrySetResult();

        await entered;

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));
    }

    /// <summary>A SETTLED list is the vendor's keystroke and not this field's — the hand typed at
    /// its own speed, the list is open and the option it would take is the one it is highlighting,
    /// carried to a screen reader as the box's own active descendant. So the box stamps no commit
    /// mark there: what takes that Enter from the form is the open list's own read
    /// (NsComboboxExpandedMarkTests), and the two guards meet exactly here.</summary>
    [Fact]
    public async Task ASettledListsEnterBelongsToTheListAndTheBoxStampsNoMark()
    {
        var cut = Mount();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        _ = cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk" }));

        Release("Vulk");

        cut.WaitForAssertion(
            () => Assert.Equal(["Armazón Vulk negro", "Armazón Vulk tostado"], Options(cut)));

        var box = cut.Find("input");

        Assert.Equal("true", box.GetAttribute("aria-expanded"));
        Assert.Null(box.GetAttribute("data-ns-commits"));

        var first = cut.FindAll(".mud-list-item")[0];

        Assert.Equal("true", first.GetAttribute("aria-selected"));
        Assert.Equal(first.GetAttribute("id"), box.GetAttribute("aria-activedescendant"));
    }

    /// <summary>And the box the operator already settled hands the key back to the policy around
    /// it: an article chosen, the list closed, and the Enter that sends the question a filter bar
    /// or a one-field dialog IS. A box that ate it there would answer nothing at all, while every
    /// other box of the same form still sent the question.</summary>
    [Fact]
    public async Task ABoxSettledOnWhatWasChosenHandsTheEnterBackToTheForm()
    {
        var cut = Mount();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        _ = cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk" }));

        Release("Vulk");

        cut.WaitForAssertion(() => Assert.Equal(2, Options(cut).Length));

        await cut.InvokeAsync(() => cut.FindAll(".mud-list-item")[1].ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(
            () => Assert.Equal(Guid.Parse("33333333-3333-3333-3333-333333333333"), _picked));

        // What a caller does with the value it is handed: the field is rendered holding it, and
        // the box reads the article — the state the operator's next Enter lands in.
        cut.Render(p => p.Add(x => x.Value, _picked));

        cut.WaitForAssertion(
            () => Assert.Equal("Armazón Vulk tostado", cut.Find("input").GetAttribute("value")));

        Assert.Null(cut.Find("input").GetAttribute("data-ns-commits"));
    }

    /// <summary>A scan into a field already holding an article selects the article the new code
    /// names (nsail#4787: Optical's Armazón): the burst replaces the held reading — ns.js selects
    /// it under the first character — and its Enter is answered like any other.</summary>
    [Fact]
    public async Task AReaderBurstOverAHeldValueTakesTheArticleTheCodeNames()
    {
        var tostado = Guid.Parse("33333333-3333-3333-3333-333333333333");

        var cut = Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, Shelf)
            .Add(x => x.Lazy, true)
            .Add(x => x.Gate, Gate)
            .Add(x => x.Value, tostado)
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value => _picked = value)));

        cut.WaitForAssertion(
            () => Assert.Equal("Armazón Vulk tostado", cut.Find("input").GetAttribute("value")));

        // The focus the burst lands in opens on the held reading, whose search answers at once.
        Release("Armazón Vulk tostado");
        Release(string.Empty);

        var entered = await Burst(cut, "7798123456789");

        _gates["7798123456789"].TrySetResult();

        await entered;

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));
    }

    /// <summary>A field nobody may write to resolves nothing: it asks no question, so there is no
    /// keystroke of its own for the key to be taken from the form for — and nothing was typed into
    /// it to resolve either way.</summary>
    [Fact]
    public async Task ABoxNobodyMayWriteToResolvesNothing()
    {
        var cut = Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, Shelf)
            .Add(x => x.Lazy, true)
            .Add(x => x.ReadOnly, true)
            .Add(x => x.Gate, Gate)
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value => _picked = value)));

        _ = cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "7798123456789" }));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        Assert.Equal(Guid.Empty, _picked);
        Assert.Null(cut.Find("input").GetAttribute("data-ns-commits"));
    }

    IRenderedComponent<SearchLookupHost> MountBrowsed()
    {
        return Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, Shelf)
            .Add(x => x.Gate, Gate)
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value => _picked = value)));
    }

    /// <summary>No per-picker opt-in: a browsed lookup that searches by the term gets the same
    /// Enter (nsail#3733).</summary>
    [Fact]
    public async Task ABrowsedSearchingLookupTakesTheBurstsAnswerToo()
    {
        var cut = MountBrowsed();

        // The focus of a browsed lookup asks for the whole set first.
        Release(string.Empty);

        var entered = await Burst(cut, "7798123456789");

        Assert.Equal(Guid.Empty, _picked);

        _gates["7798123456789"].TrySetResult();

        await entered;

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));
    }

    [Fact]
    public async Task ASecondEnterWhileTheWaitRunsDoesNotTakeTwice()
    {
        var picks = 0;
        var cut = Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, Shelf)
            .Add(x => x.Lazy, true)
            .Add(x => x.Gate, Gate)
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value =>
            {
                picks++;
                _picked = value;
            })));

        var first = await Burst(cut, "7798123456789");
        var second = cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        _gates["7798123456789"].TrySetResult();

        await first;
        await second;

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));

        Assert.Equal(1, picks);
    }

    /// <summary>The browser sends the second Enter's key up too, and the vendor picks on it: with
    /// the set already on screen it would take the highlighted row of the previous search.</summary>
    [Fact]
    public async Task ASecondEnterKeyUpDoesNotTakeTheRowOnScreen()
    {
        var cut = MountBrowsed();

        Release(string.Empty);

        var first = await Burst(cut, "7798123456789");

        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));

        Assert.Equal(Guid.Empty, _picked);

        _gates["7798123456789"].TrySetResult();

        await first;

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));
    }

    /// <summary>A second reading while the first still waits is its own wait, not a repeat.</summary>
    [Fact]
    public async Task AnEnterOnAnotherCodeWhileTheWaitRunsWaitsOnItsOwn()
    {
        var cut = Mount();

        var first = await Burst(cut, "Vulk");
        var second = await Burst(cut, "7798123456789");

        _gates["7798123456789"].TrySetResult();

        await second;

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));

        Release("Vulk");

        await first;

        Assert.Equal(Scanned, _picked);
    }

    /// <summary>What the key typed after the Enter stops: the abandoned wait asks nothing for the
    /// text that is no longer in the box. The interval is wound by hand, so the vendor never asks
    /// the typed text, whose search would hold the wait until it answered: left to the real clock,
    /// a loaded runner let that ask out before the first answer was released (testing.md, ruling
    /// 8).</summary>
    [Fact]
    public async Task AKeyTypedAfterEnterCancelsTheWait()
    {
        var clock = new HandWoundClock();

        Services.AddSingleton<TimeProvider>(clock);

        var cut = Mount();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "7798123456789" }));

        clock.Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.Equal(["7798123456789"], cut.Instance.Asked));

        var entered = cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "77981234567890" }));

        Release("7798123456789");

        await entered;

        Assert.Equal(Guid.Empty, _picked);
        Assert.Equal(["7798123456789"], cut.Instance.Asked);
    }

    /// <summary>The wait abandoned by a typed key asks nothing for the text that left the box:
    /// the search out when the key landed answers an older text, and the wait ends on that
    /// instead of asking it again. The interval is wound by hand, so the one search out is the
    /// one this case armed and not a race with the real clock (testing.md, ruling 8).</summary>
    [Fact]
    public async Task AnAbandonedWaitDoesNotAskTheTextThatLeftTheBox()
    {
        var clock = new HandWoundClock();

        Services.AddSingleton<TimeProvider>(clock);

        var cut = Mount();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk" }));

        clock.Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.Equal(["Vulk"], cut.Instance.Asked));

        var entered = cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulkan" }));

        // The vendor's search for the new text supersedes the one the key waits on, so what
        // answers when both are released is not this key's text.
        clock.Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.Equal(["Vulk", "Vulkan"], cut.Instance.Asked));

        Release("Vulk");
        Release("Vulkan");

        await entered;

        Assert.Equal(Guid.Empty, _picked);
        Assert.Equal(["Vulk", "Vulkan"], cut.Instance.Asked);
    }

    const string Unknown = "2990000501011";

    static readonly Guid Tostado = Guid.Parse("33333333-3333-3333-3333-333333333333");

    IRenderedComponent<SearchLookupHost> MountHolding(Guid held)
    {
        Release(string.Empty);
        Release("Armazón Vulk tostado");

        return Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, Shelf)
            .Add(x => x.Lazy, true)
            .Add(x => x.Gate, Gate)
            .Add(x => x.Value, held)
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value => _picked = value)));
    }

    // An Enter that answers nothing, its answer landing after the key, or before it.
    async Task Miss(IRenderedComponent<SearchLookupHost> cut, string code, string way)
    {
        if (way == "after")
        {
            var entered = await Burst(cut, code);

            Release(code);

            await entered;

            return;
        }

        Release(code);

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = code }));

        cut.WaitForAssertion(() => Assert.Contains(code, cut.Instance.Asked));
        cut.WaitForAssertion(() => Assert.Contains("mud-popover-open", cut.Markup));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
    }

    // The next scan as the box reports it, typed at the end of the text it still shows. The
    // joined text is answered too, so one asked as a single code fails the case instead of holding it.
    async Task Scan(IRenderedComponent<SearchLookupHost> cut, string shown, string code)
    {
        Release(code);
        Release(shown + code);

        _ = cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = shown + code }));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
    }

    [Theory]
    [InlineData("after", false)]
    [InlineData("before", false)]
    [InlineData("after", true)]
    [InlineData("before", true)]
    public async Task TheNextScanReplacesACodeNothingAnswered(string way, bool holds)
    {
        var cut = MountHolding(holds ? Tostado : Guid.Empty);

        await Miss(cut, Unknown, way);

        cut.WaitForAssertion(() => Assert.Equal(Unknown, cut.Find("input").GetAttribute("value")));

        await Scan(cut, Unknown, "7798123456789");

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));
        Assert.Contains("7798123456789", cut.Instance.Asked);
        Assert.DoesNotContain(Unknown + "7798123456789", cut.Instance.Asked);
    }

    /// <summary>The Escape that closes the list gives the box back to the value it holds, whose
    /// reading is nobody's typed text: an Enter on it marks nothing to replace.</summary>
    [Fact]
    public async Task AnEscapeGivesTheBoxBackToTheHeldReading()
    {
        var cut = MountHolding(Tostado);

        await Miss(cut, Unknown, "after");

        Assert.Equal(Unknown, cut.Find(".ns-lookup-keys").GetAttribute("data-ns-unanswered"));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Escape" }));

        cut.WaitForAssertion(() => Assert.Equal("Armazón Vulk tostado", cut.Find("input").GetAttribute("value")));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        Assert.Null(cut.Find(".ns-lookup-keys").GetAttribute("data-ns-unanswered"));

        await Scan(cut, string.Empty, "7798123456789");

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));
    }

    [Fact]
    public async Task TheSameUnansweredCodeScannedAgainReadsOnce()
    {
        var cut = Mount();

        await Miss(cut, Unknown, "after");
        await Scan(cut, Unknown, Unknown);

        cut.WaitForAssertion(() => Assert.Equal(Unknown, cut.Find("input").GetAttribute("value")));

        await Scan(cut, Unknown, "7798123456789");

        cut.WaitForAssertion(() => Assert.Equal(Scanned, _picked));
        Assert.DoesNotContain(cut.Instance.Asked, term => term?.Length > 13 && term.All(char.IsDigit));
    }

    /// <summary>The next code opens with the one nothing answered: the box, written with it, is
    /// asked whole by the vendor's own interval too, never cut down to its tail.</summary>
    [Fact]
    public async Task ACodeThatOpensWithTheUnansweredOneIsAskedWhole()
    {
        var clock = new HandWoundClock();

        Services.AddSingleton<TimeProvider>(clock);

        var cut = Mount();

        Release("77777");

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "77777" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "77777" + "777771" }));

        clock.Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.Contains("777771", cut.Instance.Asked));
        Assert.DoesNotContain("1", cut.Instance.Asked);
    }

    /// <summary>The box is written with what the cut left, and the next report opens with the
    /// unanswered code again: it is the new text that goes on, never cut a second time. A report
    /// that beat that render still carries the old code, and is cut.</summary>
    [Theory]
    [InlineData("777771", null, "7777712", "7777712")]
    [InlineData("777771", null, "77777" + "7777712", "7777712")]
    [InlineData("77777", null, "777772", "777772")]
    [InlineData("777771", "77777", "777772", "777772")]
    public async Task ATextThatReplacedTheUnansweredOneIsContinued(string next, string? erased, string reported, string asked)
    {
        var cut = Mount();

        foreach (var term in new[] { "77777", next, asked, reported, "1", "12", "2" })
        {
            Release(term);
        }

        await Miss(cut, "77777", "after");
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "77777" + next }));

        cut.WaitForAssertion(() => Assert.Equal(next, cut.Find("input").GetAttribute("value")));

        if (erased is not null)
        {
            await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Backspace" }));
            await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = erased }));
        }

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = reported }));

        cut.WaitForAssertion(() => Assert.Equal(asked, cut.Find("input").GetAttribute("value")));
        cut.WaitForAssertion(() => Assert.Contains(asked, cut.Instance.Asked));
        Assert.DoesNotContain(cut.Instance.Asked, term => term is "1" or "12" or "2");
    }

    [Fact]
    public async Task ATermWithSeveralAnswersIsRefinedByWhatIsTypedNext()
    {
        var cut = Mount();

        await Miss(cut, "Vulk", "after");

        cut.WaitForAssertion(() => Assert.Equal(2, Options(cut).Length));

        Release("Vulk neg");

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk neg" }));

        cut.WaitForAssertion(() => Assert.Equal(["Armazón Vulk negro"], Options(cut)));
        Assert.Contains("Vulk neg", cut.Instance.Asked);
    }
}
