// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Localization;

namespace NSail.Components.Tests;

/// <summary>Where the timeline opens, and when it opens again. The measurement is the arguments
/// recorded for nsapp.scrollToFractionAcross: how wide a day is on screen is the browser's
/// answer.</summary>
public sealed class NsTimelineOpeningTests : BunitContext
{
    const string Scroll = "nsapp.scrollToFractionAcross";

    // Ten days, the 1st to the 10th.
    static readonly DateOnly First = new(2026, 12, 1);
    static readonly DateOnly Last = new(2026, 12, 10);

    public NsTimelineOpeningTests()
    {
        Services.AddMudServices();
        Services.AddSingleton<LanguageProvider>();
        JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [Theory]
    [InlineData(0, 0.05)]
    [InlineData(3, 0.35)]
    [InlineData(9, 0.95)]
    public void NowInsideTheDays_OpensCentredOnTheMiddleOfItsDay(int day, double fraction)
    {
        Timeline(First.AddDays(day));

        Assert.Equal([(fraction, 0.5)], Openings());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10)]
    [InlineData(null)]
    public void NowOutsideTheDaysOrNull_OpensOnTheFirstDay(int? day)
    {
        Timeline(day is { } days ? First.AddDays(days) : null);

        Assert.Equal([(0d, 0d)], Openings());
    }

    [Fact]
    public void AnotherFirstDay_OpensAgain()
    {
        var cut = Timeline(First.AddDays(3));

        cut.Render(p => p.Add(x => x.From, First.AddDays(-10)));

        Assert.Equal([(0.35, 0.5), (0.675, 0.5)], Openings());

        cut.Render(p => p.Add(x => x.From, First.AddDays(5)));

        Assert.Equal((0d, 0d), Openings()[^1]);
        Assert.Equal(3, Openings().Count);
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

        Assert.Single(Openings());
    }

    IRenderedComponent<NsTimeline> Timeline(DateOnly? now)
    {
        return Render<NsTimeline>(p => p
            .Add(x => x.From, First)
            .Add(x => x.To, Last)
            .Add(x => x.Now, now)
            .Add(x => x.Groups, [new NsTimelineGroup(null, [new NsTimelineItem("a", "A", First, Last)])]));
    }

    List<(double Fraction, double Bias)> Openings()
    {
        return JSInterop.Invocations[Scroll]
            .Select(i => (Math.Round(Assert.IsType<double>(i.Arguments[2]), 6), Assert.IsType<double>(i.Arguments[3])))
            .ToList();
    }
}
