// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>A page draws the mark its host filled at the height it asks for, naming no URL.</summary>
public sealed class NsHouseMarkTests : BunitContext
{
    int _requests;

    public NsHouseMarkTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddComponentServices();
        Services.AddSingleton<IHttpClientFactory>(new FixedHttpClientFactory(() =>
        {
            _requests++;

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent([137, 80, 78, 71]) { Headers = { ContentType = new("image/png") } }
            };
        }));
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
    public void DrawsTheFilledMarkOfThePaintedSchemeAtTheAskedHeight(bool dark, string expected)
    {
        Services.AddSingleton<IHouseMarkProvider>(new StaticHouseMarkProvider(new HouseMark("/house/mark.svg", "/house/mark-dark.svg")));
        PaintScheme(dark);

        var cut = Render<NsHouseMark>(ps => ps.Add(p => p.Height, 40));

        Assert.Equal(expected, cut.Find(".ns-remote-image img").GetAttribute("src"));
        Assert.Contains("height:40px", cut.Find(".ns-remote-image").GetAttribute("style"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AMarkWithNoDarkUrlServesBothGrounds(bool dark)
    {
        Services.AddSingleton<IHouseMarkProvider>(new StaticHouseMarkProvider(new HouseMark("/house/mark.svg")));
        PaintScheme(dark);

        var cut = Render<NsHouseMark>(ps => ps.Add(p => p.Height, 40));

        Assert.Equal("/house/mark.svg", cut.Find("img").GetAttribute("src"));
    }

    [Fact]
    public void WithNoMarkFilledDrawsNothingAndRequestsNothing()
    {
        var cut = Render<NsHouseMark>(ps => ps.Add(p => p.Height, 40));

        Assert.Empty(cut.Markup.Trim());
        Assert.Equal(0, _requests);
    }
}
