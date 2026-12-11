// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Context;
using NSail.Metadata;

namespace NSail.Components.Tests;

public sealed class NsPageFaceTests : BunitContext
{
    public NsPageFaceTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton<Mediator>(new CapturingMediator());
        Services.AddSingleton<MessageContextAccessor>();
        Services.AddSingleton(new RouteTable(typeof(HomeTestPage).Assembly, []));
    }

    [Fact]
    public void TheFrameCarriesTheCallersIdMessageAndDetail()
    {
        var cut = Render<NsPageFace>(ps => ps
            .Add(p => p.Id, "ns-probe-face")
            .Add(p => p.Message, "Nothing here")
            .Add(p => p.Detail, "trace 42"));

        var frame = cut.Find("#ns-probe-face");

        Assert.Contains("Nothing here", frame.TextContent, StringComparison.Ordinal);
        Assert.Contains("trace 42", frame.TextContent, StringComparison.Ordinal);
    }

    [Fact]
    public void TheDoorBackHomeIsTheRouteTablesUrlOfTheHomePage()
    {
        var cut = Render<NsPageFace>(ps => ps
            .Add(p => p.Id, "ns-probe-face")
            .Add(p => p.Message, "Nothing here")
            .Add(p => p.HomePage, typeof(HomeTestPage)));

        Assert.Equal("/", cut.Find("#ns-probe-face a").GetAttribute("href"));
    }

    [Fact]
    public void WithoutAHomePageThereIsNoDoor()
    {
        var cut = Render<NsPageFace>(ps => ps
            .Add(p => p.Id, "ns-probe-face")
            .Add(p => p.Message, "Nothing here"));

        Assert.Empty(cut.FindAll("#ns-probe-face a"));
    }

    [Fact]
    public void TheMarkIsDrawnOnlyWhenALogoRouteIsNamed()
    {
        var without = Render<NsPageFace>(ps => ps.Add(p => p.Id, "a").Add(p => p.Message, "m"));
        var with = Render<NsPageFace>(ps => ps.Add(p => p.Id, "b").Add(p => p.Message, "m").Add(p => p.LogoUrl, "/probe/logo.svg"));

        Assert.Empty(without.FindAll(".ns-remote-image"));
        Assert.NotEmpty(with.FindAll("#b .ns-brand-column .ns-remote-image"));
    }

    [Fact]
    public void TheMessageAndTheDetailAreCenteredLines()
    {
        var cut = Render<NsPageFace>(ps => ps
            .Add(p => p.Id, "ns-probe-face")
            .Add(p => p.Message, "Nothing here")
            .Add(p => p.Detail, "trace 42"));

        var lines = cut.FindAll("#ns-probe-face .ns-page-face-line");

        Assert.Equal(["Nothing here", "trace 42"], lines.Select(line => line.TextContent.Trim()));
    }

    [Fact]
    public void TheWordsWrapAtTheFacesMeasureNotAtTheMarksColumn()
    {
        var cut = Render<NsPageFace>(ps => ps
            .Add(p => p.Id, "ns-probe-face")
            .Add(p => p.Message, "Nothing here")
            .Add(p => p.Detail, "trace 42")
            .Add(p => p.LogoUrl, "/probe/logo.svg"));

        Assert.Equal(2, cut.FindAll("#ns-probe-face .ns-page-face .ns-page-face-line").Count);
        Assert.Empty(cut.FindAll("#ns-probe-face .ns-brand-column .ns-page-face-line"));
    }

    [Fact]
    public void TheStylesheetCentersTheLinesAndCapsTheMeasure()
    {
        var css = File.ReadAllText(StylesheetPath());

        Assert.Matches(@"\.ns-page-face\s*\{[^}]*max-width:\s*40rem;", css);
        Assert.Matches(@"\.ns-page-face-line\s*\{[^}]*text-align:\s*center;", css);
        Assert.Matches(@"\.ns-brand-column\s*\{[^}]*max-width:\s*320px;", css);
    }

    static string StylesheetPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NSail.sln")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir!.FullName, "src", "Stack", "Components", "NSail.Components.Mud", "wwwroot", "ns-mud.css");
    }

    [Fact]
    public void TheCallersActionsRideBesideTheDoor()
    {
        var cut = Render<NsPageFace>(ps => ps
            .Add(p => p.Id, "ns-probe-face")
            .Add(p => p.Message, "m")
            .Add(p => p.HomePage, typeof(HomeTestPage))
            .Add(p => p.Actions, (RenderFragment)(builder => builder.AddMarkupContent(0, "<span id=\"reload\">r</span>"))));

        Assert.NotNull(cut.Find("#ns-probe-face #reload"));
    }

    [Theory]
    [InlineData(true, "/probe/logo-dark.svg")]
    [InlineData(false, "/probe/logo.svg")]
    public void TheFaceWearsTheMarkOfThePaintedScheme(bool dark, string expected)
    {
        var scheme = new PageScheme();
        scheme.Set(dark);
        Services.AddSingleton(scheme);

        var cut = Render<NsPageFace>(ps => ps
            .Add(p => p.Id, "ns-probe-face")
            .Add(p => p.Message, "m")
            .Add(p => p.LogoUrl, "/probe/logo.svg")
            .Add(p => p.DarkLogoUrl, "/probe/logo-dark.svg"));

        Assert.Equal(expected, cut.Find("img").GetAttribute("src"));
    }

    void FillHouseMark(HouseMark? mark)
    {
        Services.AddSingleton<IHouseMarkProvider>(new StaticHouseMarkProvider(mark));
    }

    void PaintScheme(bool dark)
    {
        var scheme = new PageScheme();
        scheme.Set(dark);
        Services.AddSingleton(scheme);
    }

    [Theory]
    [InlineData(true, "/house/mark-dark.svg")]
    [InlineData(false, "/house/mark.svg")]
    public void HandedNoLogoTheFaceWearsTheHouseMarkOfThePaintedScheme(bool dark, string expected)
    {
        FillHouseMark(new HouseMark("/house/mark.svg", "/house/mark-dark.svg"));
        PaintScheme(dark);

        var cut = Render<NsPageFace>(ps => ps.Add(p => p.Id, "ns-probe-face").Add(p => p.Message, "m"));

        Assert.Equal(expected, cut.Find("#ns-probe-face .ns-brand-column img").GetAttribute("src"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AHouseMarkWithNoDarkUrlServesBothGrounds(bool dark)
    {
        FillHouseMark(new HouseMark("/house/mark.svg"));
        PaintScheme(dark);

        var cut = Render<NsPageFace>(ps => ps.Add(p => p.Id, "ns-probe-face").Add(p => p.Message, "m"));

        Assert.Equal("/house/mark.svg", cut.Find("#ns-probe-face img").GetAttribute("src"));
    }

    [Theory]
    [InlineData(true, "/probe/logo-dark.svg")]
    [InlineData(false, "/probe/logo.svg")]
    public void ANamedLogoBeatsTheHouseMark(bool dark, string expected)
    {
        FillHouseMark(new HouseMark("/house/mark.svg", "/house/mark-dark.svg"));
        PaintScheme(dark);

        var cut = Render<NsPageFace>(ps => ps
            .Add(p => p.Id, "ns-probe-face")
            .Add(p => p.Message, "m")
            .Add(p => p.LogoUrl, "/probe/logo.svg")
            .Add(p => p.DarkLogoUrl, "/probe/logo-dark.svg"));

        Assert.Equal(expected, cut.Find("img").GetAttribute("src"));
    }

    [Fact]
    public void WithNoHouseMarkFilledTheFaceDrawsNoMarkAndRequestsNothing()
    {
        var requests = 0;
        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
        {
            requests++;

            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        }));

        var cut = Render<NsPageFace>(ps => ps.Add(p => p.Id, "ns-probe-face").Add(p => p.Message, "m"));

        Assert.Empty(cut.FindAll(".ns-brand-column"));
        Assert.Empty(cut.FindAll("img, picture"));
        Assert.Equal(0, requests);
    }
}
