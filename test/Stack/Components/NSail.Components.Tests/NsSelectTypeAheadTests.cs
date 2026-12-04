// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>An NsSelect's type-ahead (keyboard.md): letters typed in quick succession make one
/// prefix that marks the first option it starts, case- and accent-insensitively, and nothing is
/// chosen until Enter or a click; Home and End mark too, and so do the arrows. A typed key, Home and
/// End reach the field the way ns.js hands them over, on the span around the vendor's select, a
/// letter that joins the prefix as a repeat (ns.js measures the pause, which this suite cannot); the
/// arrows, Enter, Space and Esc go through the vendor's own key interceptor, which this suite keeps
/// real and drives.</summary>
public sealed class NsSelectTypeAheadTests : BunitContext, IAsyncLifetime
{
    static readonly string[] Countries =
    [
        "Alemania", "Argentina", "Chile", "Ecuador", "India", "Islandia", "Perú", "RAE de Hong Kong", "Uganda",
        "Uruguay", "Yemen", "Ámsterdam",
    ];

    readonly SteppedClock _clock = new();

    public NsSelectTypeAheadTests()
    {
        Services.AddMudServices();
        Services.AddSingleton<TimeProvider>(_clock);
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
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

    IRenderedComponent<TypeAheadSelectHost> Mount(string? value = null)
    {
        return Render<TypeAheadSelectHost>(ps => ps
            .Add(p => p.Items, Countries)
            .Add(p => p.Value, value));
    }

    static async Task Open(IRenderedComponent<TypeAheadSelectHost> cut)
    {
        await cut.InvokeAsync(() => cut.Find(".mud-input-control").MouseDownAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-list-item")));
    }

    // Letters typed in quick succession: each after the first joins the prefix, and so does the
    // first when it follows what was typed before within the pause.
    async Task Type(IRenderedComponent<TypeAheadSelectHost> cut, string letters, bool joins = false)
    {
        foreach (var letter in letters)
        {
            await Handed(cut, letter.ToString(), joins);

            joins = true;

            _clock.Advance(TimeSpan.FromMilliseconds(100));
        }
    }

    // A key as ns.js hands it over: on the span, past the vendor's interceptor, a repeat when it
    // came within the pause of the letter before it.
    static Task Handed(IRenderedComponent<TypeAheadSelectHost> cut, string key, bool joins = false)
    {
        return cut.InvokeAsync(() => cut.Find("span.ns-select-keys").KeyDownAsync(new KeyboardEventArgs { Key = key, Repeat = joins }));
    }

    Task Press(IRenderedComponent<TypeAheadSelectHost> cut, string key)
    {
        // The select's own element, which the interceptor is keyed by; its listbox's id shares the prefix.
        var select = cut.FindAll("[id^='select']").Select(element => element.Id!).First(id => !id.StartsWith("select-listbox", StringComparison.Ordinal));
        var keys = Services.GetRequiredService<IKeyInterceptorService>();

        return cut.InvokeAsync(() => keys.DispatchAsync(select, KeyEventKind.Down, new KeyboardEventArgs { Key = key }));
    }

    static void Marked(IRenderedComponent<TypeAheadSelectHost> cut, string option)
    {
        cut.WaitForAssertion(() =>
        {
            var input = cut.Find("input.mud-select-input");
            var active = input.GetAttribute("aria-activedescendant");

            Assert.False(string.IsNullOrEmpty(active), "nothing is marked");
            Assert.Equal(option, cut.Find($"[id='{active}']").TextContent.Trim());
        });
    }

    [Fact]
    public async Task A_typed_prefix_marks_the_first_option_it_starts_and_chooses_nothing()
    {
        var cut = Mount();

        await Open(cut);

        await Type(cut, "Ur");

        Marked(cut, "Uruguay");
        Assert.Empty(cut.Instance.Changes);

        await Type(cut, "u", joins: true);

        Marked(cut, "Uruguay");
        Assert.Empty(cut.Instance.Changes);
    }

    [Fact]
    public async Task A_prefix_is_never_read_as_its_last_letter()
    {
        var cut = Mount();

        await Open(cut);

        await Type(cut, "Chi");

        Marked(cut, "Chile");
        Assert.Empty(cut.Instance.Changes);
    }

    [Fact]
    public async Task A_pause_starts_a_new_prefix()
    {
        var cut = Mount();

        await Open(cut);

        await Type(cut, "U");

        Marked(cut, "Uganda");

        _clock.Advance(TimeSpan.FromSeconds(2));

        await Type(cut, "Ch");

        Marked(cut, "Chile");
    }

    [Fact]
    public async Task Case_and_accents_do_not_count()
    {
        var cut = Mount();

        await Open(cut);

        await Type(cut, "PERU");

        Marked(cut, "Perú");

        _clock.Advance(TimeSpan.FromSeconds(2));

        await Type(cut, "am");

        Marked(cut, "Ámsterdam");
        Assert.Empty(cut.Instance.Changes);
    }

    [Fact]
    public async Task Enter_chooses_the_marked_option_once()
    {
        var cut = Mount("Argentina");

        await Open(cut);
        await Type(cut, "Ur");

        Marked(cut, "Uruguay");

        await Press(cut, "Enter");

        cut.WaitForAssertion(() => Assert.Equal(["Uruguay"], cut.Instance.Changes));
        Assert.Equal("Uruguay", cut.Find("input.mud-select-input").GetAttribute("value"));
    }

    [Fact]
    public async Task A_choice_the_owner_refuses_returns_the_field_to_its_value()
    {
        var cut = Render<TypeAheadSelectHost>(ps => ps
            .Add(p => p.Items, Countries)
            .Add(p => p.Value, "Argentina")
            .Add(p => p.Refuses, true));

        await Open(cut);
        await Type(cut, "Ur");

        Marked(cut, "Uruguay");

        await Press(cut, "Enter");

        cut.WaitForAssertion(() => Assert.Equal(["Uruguay"], cut.Instance.Changes));
        cut.WaitForAssertion(() => Assert.Equal("Argentina", cut.Find("input.mud-select-input").GetAttribute("value")));
    }

    [Fact]
    public async Task Esc_closes_the_list_and_leaves_the_value()
    {
        var cut = Mount("Argentina");

        await Open(cut);
        await Type(cut, "Ur");

        Marked(cut, "Uruguay");

        await Press(cut, "Escape");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-list-item")));
        Assert.Empty(cut.Instance.Changes);
        Assert.Equal("Argentina", cut.Find("input.mud-select-input").GetAttribute("value"));
    }

    [Fact]
    public async Task A_letter_typed_in_the_closed_field_opens_the_list_and_marks_without_choosing()
    {
        var cut = Mount("Argentina");

        Assert.Empty(cut.FindAll(".mud-list-item"));

        await Type(cut, "Ur");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-list-item")));
        Marked(cut, "Uruguay");
        Assert.Empty(cut.Instance.Changes);
        Assert.Equal("Argentina", cut.Find("input.mud-select-input").GetAttribute("value"));
    }

    // The first letter renders the whole list before the field hears the next one, so the field's
    // own clock may have passed the pause by then; the browser's word that the letter joins is what
    // counts. Enter then chooses the mark once, and the list closes.
    [Fact]
    public async Task A_letter_the_closed_field_hears_late_still_joins_the_prefix_and_Enter_chooses_it_once()
    {
        var cut = Mount("Argentina");

        await Handed(cut, "U");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-list-item")));
        Marked(cut, "Uganda");

        _clock.Advance(TimeSpan.FromSeconds(2));

        await Handed(cut, "r", joins: true);

        Marked(cut, "Uruguay");
        Assert.Empty(cut.Instance.Changes);
        Assert.Equal("Argentina", cut.Find("input.mud-select-input").GetAttribute("value"));

        await Press(cut, "Enter");

        cut.WaitForAssertion(() => Assert.Equal(["Uruguay"], cut.Instance.Changes));
        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-list-item")));
        Assert.Equal("Uruguay", cut.Find("input.mud-select-input").GetAttribute("value"));
    }

    [Fact]
    public async Task Esc_closes_a_list_the_closed_field_opened_by_typing_and_leaves_the_value()
    {
        var cut = Mount("Argentina");

        await Type(cut, "Ch");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-list-item")));
        Marked(cut, "Chile");

        await Press(cut, "Escape");

        cut.WaitForAssertion(() => Assert.Empty(cut.FindAll(".mud-list-item")));
        Assert.Empty(cut.Instance.Changes);
        Assert.Equal("Argentina", cut.Find("input.mud-select-input").GetAttribute("value"));
    }

    [Fact]
    public async Task A_click_on_an_option_still_chooses_it_at_once()
    {
        var cut = Mount();

        await Open(cut);
        await Type(cut, "Ur");

        Marked(cut, "Uruguay");

        await cut.InvokeAsync(() => cut.FindAll(".mud-list-item").Single(item => item.TextContent.Trim() == "Chile").ClickAsync(new MouseEventArgs()));

        cut.WaitForAssertion(() => Assert.Equal(["Chile"], cut.Instance.Changes));
    }

    [Fact]
    public async Task Home_and_End_mark_the_first_and_the_last_option_and_choose_nothing()
    {
        var cut = Mount("Argentina");

        await Open(cut);

        await Handed(cut, "End");

        Marked(cut, "Ámsterdam");

        await Handed(cut, "Home");

        Marked(cut, "Alemania");
        Assert.Empty(cut.Instance.Changes);
        Assert.Equal("Argentina", cut.Find("input.mud-select-input").GetAttribute("value"));
    }

    [Fact]
    public async Task Home_in_the_closed_field_opens_the_list_and_marks_without_choosing()
    {
        var cut = Mount("Uruguay");

        await Handed(cut, "Home");

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-list-item")));
        Marked(cut, "Alemania");
        Assert.Empty(cut.Instance.Changes);
        Assert.Equal("Uruguay", cut.Find("input.mud-select-input").GetAttribute("value"));
    }

    [Theory]
    [InlineData("ArrowDown")]
    [InlineData("Enter")]
    [InlineData(" ")]
    public async Task Arrow_Down_Enter_and_Space_open_the_closed_list_and_choose_nothing(string key)
    {
        var cut = Mount("Argentina");

        Assert.Empty(cut.FindAll(".mud-list-item"));

        await Press(cut, key);

        cut.WaitForAssertion(() => Assert.NotEmpty(cut.FindAll(".mud-list-item")));
        Assert.Empty(cut.Instance.Changes);
        Assert.Equal("Argentina", cut.Find("input.mud-select-input").GetAttribute("value"));
    }

    [Fact]
    public async Task The_arrows_mark_and_only_Enter_chooses()
    {
        var cut = Mount("Argentina");

        await Open(cut);

        Marked(cut, "Argentina");

        await Press(cut, "ArrowDown");

        Marked(cut, "Chile");

        await Press(cut, "ArrowDown");
        await Press(cut, "ArrowUp");

        Marked(cut, "Chile");
        Assert.Empty(cut.Instance.Changes);
        Assert.Equal("Argentina", cut.Find("input.mud-select-input").GetAttribute("value"));

        await Press(cut, "Enter");

        cut.WaitForAssertion(() => Assert.Equal(["Chile"], cut.Instance.Changes));
    }

    sealed class SteppedClock : TimeProvider
    {
        DateTimeOffset _now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

        public void Advance(TimeSpan by)
        {
            _now += by;
        }

        public override DateTimeOffset GetUtcNow()
        {
            return _now;
        }
    }
}
