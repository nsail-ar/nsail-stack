// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using MudBlazor.Services;
using NSail.Localization;
using NSail.Metadata;

namespace NSail.Components.Tests;

/// <summary>A click on bare time — a column's track where no block stands — is reported as the
/// column's date plus the time of day at the click's height. Time a block covers is the block's,
/// and a click nobody could measure reports nothing rather than a guessed hour.</summary>
public sealed class NsTimeGridClickTests : BunitContext
{
    static readonly DateOnly Thursday = new(2026, 12, 3);

    static readonly MouseEventArgs Pointer = new() { Detail = 1, ClientY = 300 };

    readonly List<DateTime> _reported = [];

    public NsTimeGridClickTests()
    {
        Services.AddMudServices();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    IRenderedComponent<NsTimeGrid> Grid(
        RenderFragment? blocks = null,
        IReadOnlyDictionary<DateOnly, NsTimeTint>? tints = null,
        bool listens = true)
    {
        return Render<NsTimeGrid>(p =>
        {
            p.Add(x => x.From, Thursday)
                .Add(x => x.To, Thursday.AddDays(1))
                .Add(x => x.Now, Thursday.ToDateTime(new TimeOnly(10, 0)))
                .Add(x => x.Tints, tints)
                .Add(x => x.ChildContent, blocks);

            if (listens)
            {
                p.Add(x => x.OnClickAt, (DateTime at) => _reported.Add(at));
            }
        });
    }

    void Measures(double fraction)
    {
        JSInterop.Setup<double>("nsapp.fractionAt", _ => true).SetResult(fraction);
    }

    async Task Click(IRenderedComponent<NsTimeGrid> cut, string selector, int index = 0)
    {
        var element = cut.FindAll(selector)[index];

        await cut.InvokeAsync(() => element.Click(Pointer));
    }

    [Fact]
    public async Task ABareClick_ReportsTheColumnsDateAndTheTimeAtItsHeight()
    {
        Measures(0.25);

        var cut = Grid();

        await Click(cut, ".ns-time-grid-column");

        Assert.Equal([new DateTime(2026, 12, 3, 6, 0, 0)], _reported);
    }

    [Fact]
    public async Task EachColumn_ReportsItsOwnDate()
    {
        Measures(0.5);

        var cut = Grid();

        await Click(cut, ".ns-time-grid-column", 1);

        Assert.Equal([new DateTime(2026, 12, 4, 12, 0, 0)], _reported);
    }

    /// <summary>The track's bottom edge is still the column's day: the last minute of it, never
    /// midnight of the next.</summary>
    [Fact]
    public async Task TheTimeIsFlooredToTheMinute_AndStaysInsideTheDay()
    {
        Measures(0.7);

        var cut = Grid();

        await Click(cut, ".ns-time-grid-column");

        Measures(1);

        await Click(cut, ".ns-time-grid-column");

        Assert.Equal(
            [new DateTime(2026, 12, 3, 16, 48, 0), new DateTime(2026, 12, 3, 23, 59, 0)],
            _reported);
    }

    public static TheoryData<string> Faces => new() { "background", "positioned", "readonly", "inert" };

    /// <summary>Every face of a block keeps its own click, and none of them also reaches the grid.</summary>
    [Theory]
    [MemberData(nameof(Faces))]
    public async Task AClickOnABlock_IsTheBlocksAlone(string face)
    {
        Measures(0.5);

        var clicked = 0;

        var cut = Grid(builder =>
        {
            builder.OpenComponent<NsTimeBlock>(0);
            builder.AddAttribute(1, nameof(NsTimeBlock.Starts), Thursday.ToDateTime(new TimeOnly(9, 0)));
            builder.AddAttribute(2, nameof(NsTimeBlock.Duration), TimeSpan.FromHours(2));
            builder.AddAttribute(3, nameof(NsTimeBlock.Background), face == "background");
            builder.AddAttribute(4, nameof(NsTimeBlock.ReadOnly), face == "readonly");
            if (face != "inert")
            {
                builder.AddAttribute(5, nameof(NsTimeBlock.OnClick), EventCallback.Factory.Create(this, () => clicked++));
            }
            builder.CloseComponent();
        });

        // The inert face has no handler of its own: its stop ends the bubble before the column's,
        // the only handler on the way, so the dispatch finds none to call.
        if (face == "inert")
        {
            var block = cut.Find(".ns-time-block");

            await Assert.ThrowsAsync<MissingEventHandlerException>(() => cut.InvokeAsync(() => block.Click(Pointer)));
            Assert.Empty(_reported);
            return;
        }

        await Click(cut, ".ns-time-block");

        Assert.Empty(_reported);
        Assert.Equal(1, clicked);
    }

    /// <summary>A block wired for position still hears its own fraction, the grid nothing.</summary>
    [Fact]
    public async Task ABlocksOnClickAt_FiresAsBefore()
    {
        Measures(0.5);

        double? landed = null;

        var cut = Grid(builder =>
        {
            builder.OpenComponent<NsTimeBlock>(0);
            builder.AddAttribute(1, nameof(NsTimeBlock.Starts), Thursday.ToDateTime(new TimeOnly(9, 0)));
            builder.AddAttribute(2, nameof(NsTimeBlock.Duration), TimeSpan.FromHours(2));
            builder.AddAttribute(3, nameof(NsTimeBlock.OnClickAt), EventCallback.Factory.Create<double>(this, f => landed = f));
            builder.CloseComponent();
        });

        await Click(cut, ".ns-time-block");

        Assert.Equal(0.5, landed);
        Assert.Empty(_reported);
    }

    /// <summary>What the column draws over its bare time — the tint's wash and label, the now line,
    /// an hour line — is still bare time of that column.</summary>
    [Theory]
    [InlineData(".ns-time-grid-tint")]
    [InlineData(".ns-time-grid-tint-label")]
    [InlineData(".ns-time-grid-now")]
    [InlineData(".ns-time-grid-column .ns-time-grid-hour")]
    public async Task WhatTheColumnDraws_IsBareTime(string selector)
    {
        Measures(0.25);

        var cut = Grid(tints: new Dictionary<DateOnly, NsTimeTint> { [Thursday] = new("#9e9e9e", "Cerrado") });

        await Click(cut, selector);

        Assert.Equal([new DateTime(2026, 12, 3, 6, 0, 0)], _reported);
    }

    /// <summary>A grid moved to another range reports the dates it shows now, in every column.</summary>
    [Fact]
    public async Task ANewRange_IsReportedInItsOwnDates()
    {
        Measures(0.25);

        var cut = Grid();

        var week = Thursday.AddDays(7);

        cut.Render(p => p.Add(x => x.From, week).Add(x => x.To, week.AddDays(1)));

        await Click(cut, ".ns-time-grid-column");
        await Click(cut, ".ns-time-grid-column", 1);

        Assert.Equal(
            [new DateTime(2026, 12, 10, 6, 0, 0), new DateTime(2026, 12, 11, 6, 0, 0)],
            _reported);
    }

    /// <summary>A re-render — the clock's minute, a parent's own — keeps every column's handler
    /// id, so a gesture aimed at the id a render before minted still lands.</summary>
    [Fact]
    public void AReRender_KeepsEachColumnsHandler()
    {
        var cut = Grid();

        var before = HandlerIds(cut);

        cut.Render(p => p.Add(x => x.From, Thursday.AddDays(7)).Add(x => x.To, Thursday.AddDays(8)));

        Assert.Equal(2, before.Count);
        Assert.Equal(before, HandlerIds(cut));
    }

    static List<string?> HandlerIds(IRenderedComponent<NsTimeGrid> cut)
    {
        return [.. cut.FindAll(".ns-time-grid-column").Select(c => c.GetAttribute("blazor:onclick"))];
    }

    [Fact]
    public async Task AClickWithNoPointer_ReportsNothing()
    {
        Measures(0.25);

        var cut = Grid();

        var column = cut.Find(".ns-time-grid-column");

        await cut.InvokeAsync(() => column.Click(new MouseEventArgs { Detail = 0 }));

        Assert.Empty(_reported);
        Assert.Empty(JSInterop.Invocations["nsapp.fractionAt"]);
    }

    [Fact]
    public async Task AMeasurementThatThrows_ReportsNothing()
    {
        JSInterop.Setup<double>("nsapp.fractionAt", _ => true).SetException(new JSException("gone"));

        var cut = Grid();

        await Click(cut, ".ns-time-grid-column");

        Assert.Empty(_reported);
    }

    /// <summary>A listening column is time, not a control: it hears the pointer and stays out of
    /// the tab order, the keyboard contract's NsTimeGrid row.</summary>
    [Fact]
    public void AListeningColumn_TakesNoTabStop()
    {
        var cut = Grid();

        foreach (var column in cut.FindAll(".ns-time-grid-column"))
        {
            Assert.True(column.HasAttribute("blazor:onclick"));
            Assert.Equal("DIV", column.TagName);
            Assert.Null(column.GetAttribute("tabindex"));
            Assert.Null(column.GetAttribute("role"));
        }
    }

    /// <summary>A grid nobody listens to wires no handler on its columns and measures nothing.</summary>
    [Fact]
    public void AGridWithNoListener_WiresNoClick()
    {
        var cut = Grid(listens: false);

        foreach (var column in cut.FindAll(".ns-time-grid-column"))
        {
            Assert.False(column.HasAttribute("blazor:onclick"));
            Assert.Null(column.GetAttribute("tabindex"));
            Assert.DoesNotContain("cursor-pointer", column.ClassList);
        }

        Assert.Throws<MissingEventHandlerException>(() => cut.Find(".ns-time-grid-column").Click(Pointer));
        Assert.Empty(JSInterop.Invocations["nsapp.fractionAt"]);
    }
}
