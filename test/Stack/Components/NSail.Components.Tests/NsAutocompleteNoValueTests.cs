// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>nsail#5052: a scan box is a lookup in its no-value mode (OnPick). Every pick hands the
/// item to the caller and the box comes back empty with the cursor in it, holding nothing — so the
/// next reader burst lands in an empty box and is answered whole, even one that arrives before the
/// render that empties it.</summary>
public sealed class NsAutocompleteNoValueTests : BunitContext, IAsyncLifetime
{
    const string Clear = ".mud-autocomplete .mud-input-clear-button";

    static readonly SelectRef Frame = new(Guid.Parse("11111111-1111-1111-1111-111111111111"), "7798123456789 Armazón Ray-Ban");
    static readonly SelectRef Case = new(Guid.Parse("22222222-2222-2222-2222-222222222222"), "7790000000002 Estuche");
    static readonly SelectRef Black = new(Guid.Parse("33333333-3333-3333-3333-333333333333"), "Armazón Vulk negro");
    static readonly SelectRef Tan = new(Guid.Parse("44444444-4444-4444-4444-444444444444"), "Armazón Vulk tostado");

    static readonly SelectRef[] Shelf = [Frame, Case, Black, Tan];

    // Codes of different lengths, where one opens with another.
    static readonly SelectRef Nut = new(Guid.Parse("55555555-5555-5555-5555-555555555555"), "1001 Tuerca");
    static readonly SelectRef Washer = new(Guid.Parse("66666666-6666-6666-6666-666666666666"), "1002 Arandela");

    readonly ConcurrentDictionary<string, TaskCompletionSource> _gates = new(StringComparer.Ordinal);
    readonly List<SelectRef> _picked = [];
    readonly List<Guid> _values = [];

    public NsAutocompleteNoValueTests()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(NsAutocompleteNoValueTests).Assembly, []));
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

    IRenderedComponent<SearchLookupHost> Mount(Func<string?, Task>? gate = null, bool quickAdd = false, SelectRef[]? rows = null, bool handWound = false)
    {
        if (handWound)
        {
            Services.AddSingleton<TimeProvider>(new HandWoundClock());
        }

        return Render<SearchLookupHost>(p =>
        {
            p.Add(x => x.Rows, rows ?? Shelf)
                .Add(x => x.Lazy, true)
                .Add(x => x.Gate, gate)
                .Add(x => x.OnPick, EventCallback.Factory.Create<SelectRef>(this, item => _picked.Add(item)))
                .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value => _values.Add(value)));

            if (quickAdd)
            {
                p.Add(x => x.OnQuickAdd, EventCallback.Factory.Create<QuickAddEventArgs<SelectRef>>(this, args => args.Item = Case));
            }
        });
    }

    // A reader's code and its Enter, the search for it left out until the key has landed. Its
    // cases wind the vendor's interval by hand (handWound) and never wind it, so the key's own ask
    // is the one search out: left to the real clock, a loaded runner let the vendor ask first.
    async Task Burst(IRenderedComponent<SearchLookupHost> cut, string text, string? answered = null)
    {
        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        _ = cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = text }));

        var entered = cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        Held(answered ?? text).TrySetResult();

        await entered;
    }

    // The field holds nothing after a pick: the box is empty, no (x) is drawn, the glyph stays,
    // the cursor was asked back into the box, and no value was ever raised.
    async Task Spent(IRenderedComponent<SearchLookupHost> cut)
    {
        cut.WaitForAssertion(() => Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty));
        Assert.Empty(cut.FindAll(Clear));
        Assert.Contains("ns-lookup-lazy", cut.Find(".ns-lookup-keys").ClassList);
        Assert.Null(cut.Find(".ns-lookup-keys").GetAttribute("data-ns-held"));
        Assert.Contains(await cut.CallsAsync(JSInterop), invocation => invocation.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(_values);
    }

    [Fact]
    public async Task AReaderCodeWithOneAnswerIsHandedOverAndTheBoxEmpties()
    {
        var cut = Mount(Gate, handWound: true);

        await Burst(cut, "7798123456789");

        cut.WaitForAssertion(() => Assert.Equal([Frame], _picked));
        await Spent(cut);
    }

    [Fact]
    public async Task AClickOnARowIsHandedOverAndTheBoxEmpties()
    {
        var cut = Mount();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk" }));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".mud-list-item").Count));

        await cut.InvokeAsync(() => cut.FindAll(".mud-list-item")[1].ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal([Tan], _picked));
        await Spent(cut);
    }

    [Fact]
    public async Task AnArrowAndEnterIsHandedOverAndTheBoxEmpties()
    {
        var cut = Mount();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk" }));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".mud-list-item").Count));

        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "ArrowDown" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));

        cut.WaitForAssertion(() => Assert.Equal([Tan], _picked));
        await Spent(cut);
    }

    [Fact]
    public async Task AQuickAddIsHandedOverAndTheBoxEmpties()
    {
        var cut = Mount(quickAdd: true);

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Zeta" }));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".ns-lookup-quick-add")));

        await cut.InvokeAsync(() => cut.Find(".ns-lookup-quick-add").ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal([Case], _picked));
        await Spent(cut);
    }

    [Fact]
    public async Task TheSameRowPickedTwiceIsHandedOverTwice()
    {
        var cut = Mount();

        for (var i = 0; i < 2; i++)
        {
            await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
            await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk" }));

            cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".mud-list-item").Count));

            await cut.InvokeAsync(() => cut.FindAll(".mud-list-item")[0].ClickAsync(new MouseEventArgs()));

            cut.WaitForAssertion(() => Assert.Equal(i + 1, _picked.Count));
        }

        Assert.Equal([Black, Black], _picked);
        await Spent(cut);
    }

    [Fact]
    public async Task TheNextBurstLandsInTheEmptyBoxAndIsAnsweredWhole()
    {
        var cut = Mount(Gate, handWound: true);

        await Burst(cut, "7798123456789");
        cut.WaitForAssertion(() => Assert.Single(_picked));

        await Burst(cut, "7790000000002");

        cut.WaitForAssertion(() => Assert.Equal([Frame, Case], _picked));
        await Spent(cut);
    }

    // The browser still shows the spent code when the next burst lands — the render that empties
    // the box has not reached it — so the box reports the two codes as one text.
    [Fact]
    public async Task ABurstTypedOntoTheSpentCodeIsAnsweredWhole()
    {
        var cut = Mount(Gate, handWound: true);

        await Burst(cut, "7798123456789");
        cut.WaitForAssertion(() => Assert.Single(_picked));

        await Burst(cut, "7798123456789" + "7790000000002", answered: "7790000000002");

        cut.WaitForAssertion(() => Assert.Equal([Frame, Case], _picked));
        Assert.DoesNotContain("77981234567897790000000002", cut.Instance.Asked);
        await Spent(cut);
    }

    // A row picked off part of its code: the vendor writes the row's reading, which opens with what
    // was typed, and the next burst lands on that reading. The whole reading is cut, never just the
    // typed part, so no tail of it is asked and the next code is answered whole.
    [Fact]
    public async Task ABurstTypedOntoAPickedReadingIsAnsweredWhole()
    {
        var cut = Mount(Gate);

        Held("7798").TrySetResult();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "7798" }));

        cut.WaitForAssertion(() => Assert.Single(cut.FindAll(".mud-list-item")));

        await cut.InvokeAsync(() => cut.Find(".mud-list-item").ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal([Frame], _picked));

        // The Enter is returned, not awaited: cut short, it would wait on the tail's search forever.
        Task entered = Task.CompletedTask;

        await cut.InvokeAsync(() =>
        {
            _ = cut.Find("input").InputAsync(new ChangeEventArgs { Value = Frame.DisplayName + "7790000000002" });

            entered = cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" });
        });

        Held("7790000000002").TrySetResult();

        cut.WaitForAssertion(() => Assert.Equal([Frame, Case], _picked));
        await entered;
        Assert.DoesNotContain(cut.Instance.Asked, term => term is not null && term.Contains("Ray-Ban", StringComparison.Ordinal));
        await Spent(cut);
    }

    // nsail#5100: a reader scans faster than the search answers. Each code's Enter lands while its
    // search is still out, and the browser reports the next code typed onto the one before it. The
    // Enters are returned, not awaited: one whose entry ran into the next waits on a search for the
    // joined text that is never answered, and the picks are what says so.
    async Task<Task> Scans(IRenderedComponent<SearchLookupHost> cut, params string[] codes)
    {
        var box = string.Empty;
        var entered = new List<Task>();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        foreach (var code in codes)
        {
            box += code;

            // Found and raised in one dispatch: the render each key causes replaces the handlers.
            await cut.InvokeAsync(() =>
            {
                _ = cut.Find("input").InputAsync(new ChangeEventArgs { Value = box });

                entered.Add(cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));
            });
        }

        foreach (var code in codes)
        {
            Held(code).TrySetResult();
        }

        return Task.WhenAll(entered);
    }

    [Fact]
    public async Task AnEnterWhoseSearchIsStillOutEndsItsEntry()
    {
        var cut = Mount(Gate);

        var entered = await Scans(cut, "7798123456789", "7790000000002");

        cut.WaitForAssertion(() => Assert.Equal([Frame, Case], _picked));
        await entered;
        Assert.DoesNotContain("77981234567897790000000002", cut.Instance.Asked);
        await Spent(cut);
    }

    // A text inserted with its line breaks, as the page hands it over before the one-line box
    // turns them into spaces (ns.js, lineEntries): the box's text with the insertion in its place.
    async Task Insert(IRenderedComponent<SearchLookupHost> cut, string text)
    {
        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        var call = Assert.Single(await cut.CallsAsync(JSInterop), invocation => invocation.Identifier == "nsapp.lineEntries");
        var reader = Assert.IsType<DotNetObjectReference<InsertedText>>(call.Arguments[1]).Value;

        await reader.Insert(text);
    }

    [Theory]
    [InlineData("7798123456789\n7790000000002")]
    [InlineData("7798123456789\n7790000000002\n")]
    [InlineData("7798123456789\r\n7790000000002\r\n")]
    public async Task EachLineOfAnInsertedTextIsAnEntry(string text)
    {
        var cut = Mount(Gate);

        await Insert(cut, text);

        Held("7798123456789").TrySetResult();
        Held("7790000000002").TrySetResult();

        cut.WaitForAssertion(() => Assert.Equal([Frame, Case], _picked));
        Assert.All(cut.Instance.Asked, term => Assert.DoesNotContain('\n', term ?? string.Empty));
        Assert.DoesNotContain("7798123456789 7790000000002", cut.Instance.Asked);
        await Spent(cut);
    }

    [Theory]
    [InlineData("0000000000000")]
    [InlineData("Vulk")]
    public async Task AnInsertedLineWithNoOneAnswerIsNotHandedAndDoesNotMerge(string unknown)
    {
        var cut = Mount(Gate);

        await Insert(cut, $"7798123456789\n{unknown}\n7790000000002\n");

        Held("7798123456789").TrySetResult();
        Held(unknown).TrySetResult();
        Held("7790000000002").TrySetResult();

        cut.WaitForAssertion(() => Assert.Equal([Frame, Case], _picked));
        Assert.DoesNotContain(cut.Instance.Asked, term => term is not null && term.Length > unknown.Length && term.Contains(unknown, StringComparison.Ordinal));
        await Spent(cut);
    }

    // A lookup holding a value takes inserted text as typed text: the page is never handed it.
    [Fact]
    public async Task AHeldLookupIsNotHandedInsertedText()
    {
        var cut = Render<SearchLookupHost>(p => p
            .Add(x => x.Rows, Shelf)
            .Add(x => x.Lazy, true)
            .Add(x => x.ValueChanged, EventCallback.Factory.Create<Guid>(this, value => _values.Add(value))));

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        Assert.DoesNotContain(await cut.CallsAsync(JSInterop), invocation => invocation.Identifier == "nsapp.lineEntries");
    }

    [Theory]
    [InlineData("0000000000000")]
    [InlineData("Vulk")]
    public async Task AnEntryWithNoOneAnswerIsNotHandedAndDoesNotMerge(string unknown)
    {
        var cut = Mount(Gate);

        var entered = await Scans(cut, "7798123456789", unknown, "7790000000002");

        cut.WaitForAssertion(() => Assert.Equal([Frame, Case], _picked));
        await entered;
        Assert.DoesNotContain(cut.Instance.Asked, term => term is not null && term.Length > unknown.Length && term.Contains(unknown, StringComparison.Ordinal));
        Assert.DoesNotContain(cut.Instance.Asked, term => term is not null && term.Length > 13 && term.All(char.IsDigit));
        await Spent(cut);
    }

    // The entry is its place in the burst, not its text: the same code scanned twice is two lines.
    [Fact]
    public async Task TheSameCodeScannedTwiceInABurstIsHandedTwice()
    {
        var cut = Mount(Gate);

        var entered = await Scans(cut, "7798123456789", "7798123456789");

        cut.WaitForAssertion(() => Assert.Equal([Frame, Frame], _picked));
        await entered;
        Assert.DoesNotContain("77981234567897798123456789", cut.Instance.Asked);
        await Spent(cut);
    }

    // The first code answered before the second lands: the second is cut off the spent reading of
    // the first and is a code of its own.
    [Fact]
    public async Task TheSameCodeScannedAfterItsAnswerIsHandedAgain()
    {
        var cut = Mount(Gate);

        Held("7798123456789").TrySetResult();

        var entered = await Scans(cut, "7798123456789", "7798123456789");

        cut.WaitForAssertion(() => Assert.Equal([Frame, Frame], _picked));
        await entered;
        await Spent(cut);
    }

    // An ended entry is cut off the box once: a longer code that opens with it is not cut again.
    [Fact]
    public async Task ACodeThatOpensWithAnEndedOneIsAnsweredWhole()
    {
        var cut = Mount(Gate, rows: [Nut, Washer]);

        var entered = await Scans(cut, "100", "1001");

        cut.WaitForAssertion(() => Assert.Equal([Nut], _picked));
        await entered;
        Assert.DoesNotContain("1", cut.Instance.Asked);
        Assert.DoesNotContain("1001001", cut.Instance.Asked);
        await Spent(cut);
    }

    Task Gate(string? term)
    {
        return Held(term).Task;
    }

    // An Escape is the innermost open thing's (ui/menus.md): pressed while an Enter on a text
    // several rows match is still waiting for its answer, the answer opens no list behind it,
    // and the next term typed is listed again.
    [Fact]
    public async Task AnEscapeBeforeAnEntrysAnswerKeepsItsListClosed()
    {
        var cut = Mount(Gate);

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk" }));

        cut.WaitForAssertion(() => Assert.Contains("Vulk", cut.Instance.Asked));

        var entered = cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Escape" }));

        Held("Vulk").TrySetResult();

        await entered;
        await StaysClosed(cut);

        Assert.Empty(_picked);

        Held("Armazón").TrySetResult();

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Armazón" }));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-popover-open .mud-list-item")));
    }

    // Every search out when the Escape lands is answered behind it, not only the first to land.
    [Fact]
    public async Task AnEscapeOutlivesEverySearchThatWasOut()
    {
        var cut = Mount(Gate);

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vul" }));

        cut.WaitForAssertion(() => Assert.Contains("Vul", cut.Instance.Asked));

        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk" }));

        cut.WaitForAssertion(() => Assert.Contains("Vulk", cut.Instance.Asked));

        await Escapes(cut);

        Held("Vul").TrySetResult();

        await StaysClosed(cut);

        Held("Vulk").TrySetResult();

        await StaysClosed(cut);
    }

    // The vendor's interval runs out while the Escape is held down: the search it starts is of the
    // term typed before the key, not a new ask.
    [Fact]
    public async Task AnEscapeOutlivesTheIntervalThatEndsUnderIt()
    {
        var clock = new HandWoundClock();

        Services.AddSingleton<TimeProvider>(clock);

        var cut = Mount(Gate);

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = "Vulk" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));

        clock.Advance(TimeSpan.FromSeconds(1));

        cut.WaitForAssertion(() => Assert.Contains("Vulk", cut.Instance.Asked));

        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Escape" }));

        Held("Vulk").TrySetResult();

        await StaysClosed(cut);
    }

    static async Task Escapes(IRenderedComponent<SearchLookupHost> cut)
    {
        await cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Escape" }));
        await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Escape" }));
    }

    static async Task StaysClosed(IRenderedComponent<SearchLookupHost> cut)
    {
        await Task.Delay(300);

        Assert.Empty(cut.FindAll(".mud-popover-open .mud-list-item"));
    }

    const string Unknown = "2990000501011";

    // A text typed and left until its search has answered, with no Enter.
    async Task Settle(IRenderedComponent<SearchLookupHost> cut, string text)
    {
        Held(text).TrySetResult();

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));
        await cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = text }));

        cut.WaitForAssertion(() => Assert.Contains(text, cut.Instance.Asked));
        cut.WaitForAssertion(() => Assert.Contains("mud-popover-open", cut.Markup));
    }

    static Task Press(IRenderedComponent<SearchLookupHost> cut, string key)
    {
        return cut.InvokeAsync(async () =>
        {
            await cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = key });
            await cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = key });
        });
    }

    // An Enter that takes nothing: its answer lands after the key, or before it.
    async Task Miss(IRenderedComponent<SearchLookupHost> cut, string text, string way)
    {
        if (way == "after")
        {
            await Burst(cut, text);
            await cut.InvokeAsync(() => cut.Find("input").KeyUpAsync(new KeyboardEventArgs { Key = "Enter" }));

            return;
        }

        await Settle(cut, text);
        await Press(cut, "Enter");
    }

    // The next scan as the box reports it, typed at the end of the text it shows. The joined text is
    // answered too, so one asked as a single code fails the case instead of holding it.
    Task Next(IRenderedComponent<SearchLookupHost> cut, string shown, string code)
    {
        Held(shown + code).TrySetResult();

        return Burst(cut, shown + code, answered: code);
    }

    static void Alone(IRenderedComponent<SearchLookupHost> cut, string first, string second)
    {
        Assert.DoesNotContain(cut.Instance.Asked, term => term is not null && term.Contains(first + second, StringComparison.Ordinal));
        Assert.Contains(second, cut.Instance.Asked);
    }

    [Theory]
    [InlineData("after")]
    [InlineData("before")]
    public async Task TheNextScanReplacesACodeNothingAnswered(string way)
    {
        var cut = Mount(Gate);

        await Miss(cut, Unknown, way);

        cut.WaitForAssertion(() => Assert.Equal(Unknown, cut.Find("input").GetAttribute("value")));
        Assert.Equal(Unknown, cut.Find(".ns-lookup-keys").GetAttribute("data-ns-unanswered"));

        await Next(cut, Unknown, "7790000000002");

        cut.WaitForAssertion(() => Assert.Equal([Case], _picked));
        Alone(cut, Unknown, "7790000000002");
        await Spent(cut);
    }

    [Theory]
    [InlineData("after")]
    [InlineData("before")]
    public async Task TheSameUnansweredCodeScannedAgainReadsOnce(string way)
    {
        var cut = Mount(Gate);

        await Miss(cut, Unknown, way);
        await Next(cut, Unknown, Unknown);

        cut.WaitForAssertion(() => Assert.Equal(Unknown, cut.Find("input").GetAttribute("value")));

        await Next(cut, Unknown, "7790000000002");

        cut.WaitForAssertion(() => Assert.Equal([Case], _picked));
        Assert.DoesNotContain(cut.Instance.Asked, term => term?.Length > 13);
    }

    [Fact]
    public async Task ACodeThatOpensWithTheUnansweredOneIsAnsweredWhole()
    {
        var cut = Mount(Gate, rows: [Nut, Washer]);

        // Two answers and none picked.
        await Miss(cut, "100", "after");
        await Next(cut, "100", "1001");

        cut.WaitForAssertion(() => Assert.Equal([Nut], _picked));
        Assert.DoesNotContain("1", cut.Instance.Asked);
        await Spent(cut);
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
        var cut = Mount(Gate);

        foreach (var term in new[] { "77777", next, asked, reported, "1", "12", "2" })
        {
            Held(term).TrySetResult();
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

    [Theory]
    [InlineData("after")]
    [InlineData("before")]
    public async Task AnInsertedScanReplacesACodeNothingAnswered(string way)
    {
        var cut = Mount(Gate);

        await Miss(cut, Unknown, way);

        Held("7790000000002").TrySetResult();
        await Insert(cut, Unknown + "7790000000002\n");

        cut.WaitForAssertion(() => Assert.Equal([Case], _picked));
        Alone(cut, Unknown, "7790000000002");
        await Spent(cut);
    }

    // The Escape that closes the list empties the box, so the next scan is alone in it.
    [Theory]
    [InlineData(Unknown)]
    [InlineData("Vulk")]
    public async Task AScanAfterAnEscapeIsAnsweredWhole(string text)
    {
        var cut = Mount(Gate);

        await Miss(cut, text, "after");
        await Escapes(cut);

        cut.WaitForAssertion(() => Assert.Equal(string.Empty, cut.Find("input").GetAttribute("value") ?? string.Empty));
        Assert.Null(cut.Find(".ns-lookup-keys").GetAttribute("data-ns-unanswered"));

        await Burst(cut, "7790000000002");

        cut.WaitForAssertion(() => Assert.Equal([Case], _picked));
        await Spent(cut);
    }

    [Fact]
    public async Task TheNextScanReplacesATermWithSeveralAnswersAndNonePicked()
    {
        var cut = Mount(Gate);

        await Miss(cut, "Vulk", "after");

        Assert.Empty(_picked);

        await Next(cut, "Vulk", "7790000000002");

        cut.WaitForAssertion(() => Assert.Equal([Case], _picked));
        Alone(cut, "Vulk", "7790000000002");
        await Spent(cut);
    }

    [Theory]
    [InlineData("End")]
    [InlineData("Home")]
    [InlineData("ArrowLeft")]
    public async Task AKeyThatMovesInTheTextLeavesItToBeEdited(string key)
    {
        var cut = Mount(Gate);

        await Miss(cut, Unknown, "after");
        await Press(cut, key);

        Assert.Null(cut.Find(".ns-lookup-keys").GetAttribute("data-ns-unanswered"));

        await Settle(cut, Unknown + "8");
    }

    [Fact]
    public async Task APressInTheBoxLeavesTheTextToBeEdited()
    {
        var cut = Mount(Gate);

        await Miss(cut, Unknown, "after");
        await cut.InvokeAsync(() => cut.Find("input").TriggerEventAsync("onpointerdown", new PointerEventArgs()));

        await Settle(cut, Unknown + "8");
    }

    // The gesture comes while the Enter's search is still out: the answer that lands after it
    // leaves the text to be edited.
    [Fact]
    public async Task AnEditBegunBeforeTheAnswerKeepsTheText()
    {
        var cut = Mount(Gate, handWound: true);

        await cut.InvokeAsync(() => cut.Find("input").FocusAsync(new FocusEventArgs()));

        _ = cut.InvokeAsync(() => cut.Find("input").InputAsync(new ChangeEventArgs { Value = Unknown }));

        var entered = cut.InvokeAsync(() => cut.Find("input").KeyDownAsync(new KeyboardEventArgs { Key = "Enter" }));

        await Press(cut, "End");
        Held(Unknown).TrySetResult();
        await entered;

        Assert.Null(cut.Find(".ns-lookup-keys").GetAttribute("data-ns-unanswered"));

        await Burst(cut, Unknown + "8");

        Assert.Contains(Unknown + "8", cut.Instance.Asked);
    }

    [Fact]
    public async Task ATermWithNoEnterIsContinuedThoughNothingAnsweredIt()
    {
        var cut = Mount(Gate);

        await Settle(cut, "Vulc");

        Assert.Null(cut.Find(".ns-lookup-keys").GetAttribute("data-ns-unanswered"));

        await Settle(cut, "Vulcano");
    }
}
