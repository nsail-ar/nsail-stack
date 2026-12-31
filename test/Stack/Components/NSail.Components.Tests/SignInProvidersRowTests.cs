// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using AngleSharp.Dom;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>The sign-in providers' block stands every button on a row of its own, whether it is a
/// command or a link, and a refusal text on another. bUnit lays nothing out, so the shipped
/// selectors are run over the faces the components really render; the drawn columns are measured
/// by the browser suite's SignInProvidersBrowserTests.</summary>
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

    /// <summary>A name in lower case is a command, one in upper case a provider's link, and
    /// <c>refusal</c> a text.</summary>
    [Theory]
    [InlineData("NSAIL")]
    [InlineData("mail")]
    [InlineData("mail NSAIL")]
    [InlineData("NSAIL GOOGLE mail")]
    [InlineData("NSAIL GOOGLE APPLE FACEBOOK")]
    [InlineData("mail NSAIL GOOGLE APPLE FACEBOOK")]
    [InlineData("NSAIL refusal GOOGLE")]
    [InlineData("refusal mail NSAIL")]
    public void EveryButtonAndTextTakesAWholeRow(string ways)
    {
        Assert.Equal(ways, string.Join(' ', WholeRows(RenderBlock(ways, target: null))));
    }

    /// <summary>A link the surface drives itself wears the other wrapper.</summary>
    [Theory]
    [InlineData("NSAIL")]
    [InlineData("mail NSAIL")]
    public void ALinkThatOpensASurfaceTakesAWholeRowAlike(string ways)
    {
        var block = RenderBlock(ways, Surfaces.Aside);

        Assert.NotNull(block.QuerySelector(":scope > .ns-link-intercept"));
        Assert.Equal(ways, string.Join(' ', WholeRows(block)));
    }

    /// <summary>The columns are the block's own: a button and its content only borrow them, and
    /// the links' wrappers have no box of their own to be laid out.</summary>
    [Fact]
    public void EveryButtonBorrowsTheBlocksColumnsPastTheLinksWrapper()
    {
        var css = Stylesheet();

        Assert.Matches(@"\.ns-sign-in-providers \.mud-button-root\.mud-button-filled \{[^}]*grid-template-columns: subgrid;", css);
        Assert.Matches(@"\.ns-sign-in-providers \.mud-button-label \{[^}]*grid-template-columns: subgrid;", css);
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

    /// <summary>What the block's shipped whole-row rule reaches, in the block's order: the
    /// buttons and the texts. A link's wrapper has no box, and a button's content is inside one.
    /// </summary>
    static IEnumerable<string> WholeRows(IElement block)
    {
        var rule = Assert.Single(Regex.Matches(
            Stylesheet(),
            @"(?<=^|\})\s*(?<selector>\.ns-sign-in-providers[^{}]*)\{\s*grid-column: 1 / -1;\s*\}"));

        return block.QuerySelectorAll("*")
            .Where(x => x.Matches(rule.Groups["selector"].Value.Trim()))
            .Where(x => !x.Matches(".ns-link-intercept, .ns-link-leaves, .mud-button-label"))
            .Select(x => x.TextContent.Trim());
    }

    static string Stylesheet()
    {
        return Regex.Replace(HouseStylesheet.Read(), @"/\*.*?\*/", "", RegexOptions.Singleline);
    }
}
