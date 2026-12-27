// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>The sign-in providers' block stands its buttons two to a row, and one alone or an odd
/// last takes its whole row, whether it is a command or a link. bUnit lays nothing out, so the
/// shipped selectors are run over the faces the components really render; the drawn width is the
/// sign-in page's walk.</summary>
public sealed class SignInProvidersRowTests : BunitContext
{
    const string Refusal = "refusal";

    public SignInProvidersRowTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
    }

    /// <summary>AC1, AC2, AC3, K1, K2, K3: a name in lower case is a command, one in upper case a
    /// provider's link, and <c>refusal</c> a text.</summary>
    [Theory]
    [InlineData("NSAIL", "NSAIL")]
    [InlineData("mail NSAIL GOOGLE", "GOOGLE")]
    [InlineData("NSAIL GOOGLE mail", "mail")]
    [InlineData("NSAIL GOOGLE APPLE", "APPLE")]
    [InlineData("mail NSAIL", "")]
    [InlineData("NSAIL mail", "")]
    [InlineData("NSAIL GOOGLE APPLE FACEBOOK", "")]
    [InlineData("mail", "mail")]
    [InlineData("NSAIL refusal", "NSAIL refusal")]
    [InlineData("refusal NSAIL", "refusal NSAIL")]
    [InlineData("NSAIL refusal GOOGLE", "refusal")]
    [InlineData("mail NSAIL refusal GOOGLE", "refusal GOOGLE")]
    public void OnlyALoneOrOddLastButtonAndATextTakeAWholeRow(string ways, string wholeRows)
    {
        Assert.Equal(wholeRows, string.Join(' ', WholeRows(RenderBlock(ways, target: null))));
    }

    /// <summary>AC1, AC3: a link the surface drives itself wears the other wrapper.</summary>
    [Theory]
    [InlineData("NSAIL", "NSAIL")]
    [InlineData("mail NSAIL", "")]
    public void ALinkThatOpensASurfaceIsPairedAlike(string ways, string wholeRows)
    {
        var block = RenderBlock(ways, Surfaces.Aside);

        Assert.NotNull(block.QuerySelector(":scope > .ns-link-intercept"));
        Assert.Equal(wholeRows, string.Join(' ', WholeRows(block)));
    }

    /// <summary>AC3, K1: what does not take a whole row takes one of two equal columns, and the
    /// wrappers have no box of their own to be laid out.</summary>
    [Fact]
    public void TheRowIsTwoEqualColumnsLaidOutPastTheLinksWrapper()
    {
        var css = Stylesheet();

        Assert.Matches(@"\.ns-sign-in-providers \{[^}]*grid-template-columns: repeat\(2, minmax\(0, 1fr\)\);", css);
        Assert.Matches(@"\.ns-link-intercept,\s*\.ns-link-leaves \{\s*display: contents;", css);
    }

    IElement RenderBlock(string ways, Surface? target)
    {
        return Render<NsStack>(p =>
        {
            p.Add(x => x.Class, "ns-sign-in-providers");

            foreach (var way in ways.Split(' '))
            {
                if (way == Refusal)
                {
                    p.AddChildContent<NsText>(t => t.AddChildContent(way));
                }
                else if (way == way.ToLowerInvariant())
                {
                    p.AddChildContent<NsButton>(b => b
                        .Add(x => x.As, NsAs.Default)
                        .Add(x => x.Icon, NsIcons.Badge)
                        .Add(x => x.Label, way));
                }
                else
                {
                    p.AddChildContent<NsLink>(l => l
                        .Add(x => x.Href, $"/iam/external/{way}")
                        .Add(x => x.Target, target)
                        .Add(x => x.As, NsAs.Default)
                        .Add(x => x.Icon, NsIcons.Badge)
                        .Add(x => x.Label, way));
                }
            }
        }).Find(".ns-sign-in-providers");
    }

    /// <summary>What each shipped whole-row rule of the block reaches, in the block's order. A
    /// link's wrapper is left out: it has no box, so a column on it draws nothing.</summary>
    static IEnumerable<string> WholeRows(IElement block)
    {
        var selectors = Regex
            .Matches(Stylesheet(), @"(?<=^|\})\s*(?<selector>\.ns-sign-in-providers[^{}]*)\{\s*grid-column: 1 / -1;\s*\}")
            .Select(x => x.Groups["selector"].Value.Trim())
            .ToList();

        Assert.Equal(2, selectors.Count);

        return block.QuerySelectorAll("*")
            .Where(x => selectors.Any(x.Matches))
            .Where(x => !x.ClassList.Contains("ns-link-intercept") && !x.ClassList.Contains("ns-link-leaves"))
            .Select(x => x.TextContent.Trim());
    }

    static string Stylesheet()
    {
        return Regex.Replace(HouseStylesheet.Read(), @"/\*.*?\*/", "", RegexOptions.Singleline);
    }
}
