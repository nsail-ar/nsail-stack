// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>When the timeline asks the browser to open it, and when it asks again. Where it lands
/// is the browser's answer, read in NsTimelineBrowserTests.</summary>
public sealed class NsTimelineOpeningTests : BunitContext
{
    const string Open = "nsapp.openTimeline";

    // Ten days, the 1st to the 10th.
    static readonly DateOnly First = new(2026, 12, 1);
    static readonly DateOnly Last = new(2026, 12, 10);

    public NsTimelineOpeningTests()
    {
        Services.AddMudServices();
        Services.AddSingleton<LanguageProvider>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    // One call, whether it has a size yet or not: a closed tab is the browser's to wait out.
    [Fact]
    public void OnArrival_ItOpensOnce()
    {
        Timeline(First.AddDays(3));

        Assert.Single(JSInterop.Invocations[Open]);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, true)]
    [InlineData(9, true)]
    [InlineData(10, false)]
    [InlineData(null, false)]
    public void TheLineItOpensOn_IsDrawnOnlyWhereTodayIsWithinItsDays(int? day, bool drawn)
    {
        var cut = Timeline(day is { } days ? First.AddDays(days) : null);

        Assert.Equal(drawn ? 1 : 0, cut.FindAll(".ns-timeline-now").Count);
    }

    [Fact]
    public void AnotherFirstDay_OpensAgain()
    {
        var cut = Timeline(First.AddDays(3));

        cut.Render(p => p.Add(x => x.From, First.AddDays(-10)));

        Assert.Equal(2, JSInterop.Invocations[Open].Count);

        cut.Render(p => p.Add(x => x.From, First.AddDays(5)));

        Assert.Equal(3, JSInterop.Invocations[Open].Count);
    }

    [Fact]
    public void TheSameFirstDay_StaysWhereThePersonScrolledIt()
    {
        var cut = Timeline(First.AddDays(3));

        cut.Render(p => p
            .Add(x => x.From, First)
            .Add(x => x.To, Last.AddDays(20))
            .Add(x => x.Now, First.AddDays(4))
            .Add(x => x.Groups, [new NsTimelineGroup("Obra", [new NsTimelineItem("b", "B", First, Last)])]));

        Assert.Single(JSInterop.Invocations[Open]);
    }

    IRenderedComponent<NsTimeline> Timeline(DateOnly? now)
    {
        return Render<NsTimeline>(p => p
            .Add(x => x.From, First)
            .Add(x => x.To, Last)
            .Add(x => x.Now, now)
            .Add(x => x.Groups, [new NsTimelineGroup(null, [new NsTimelineItem("a", "A", First, Last)])]));
    }
}
