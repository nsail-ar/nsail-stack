// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using AngleSharp.Dom;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Localization;
using NSail.Messaging.Runtime;
using NSail.Metadata;

namespace NSail.Components.Tests;

[Route("/group-count/tickets")]
[Authorize<OwnRead>]
public sealed class GroupCountTicketsProbePage : ComponentBase;

[Route("/group-count/alerts")]
[Authorize<OwnRead>]
public sealed class GroupCountAlertsProbePage : ComponentBase;

/// <summary>nsail#4798: a collapsed group hid the number on every entry inside it, so nobody saw
/// that something was waiting under it. Its row now draws the sum of what its drawn entries
/// would draw, read from the counts the drawer already asked — never a count of its own.</summary>
public sealed class NsNavMenuGroupCountTests : BunitContext, IAsyncLifetime
{
    // The vendor's popover service AddMudServices registers is IAsyncDisposable only — a
    // synchronous dispose of the container throws on it.
    Task IAsyncLifetime.InitializeAsync()
    {
        return Task.CompletedTask;
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await DisposeAsync();
    }

    readonly CapturingMediator _mediator = new();

    readonly CountingNavCount _tickets = new("Tickets") { Answer = 3 };

    readonly CountingNavCount _alerts = new("Alerts") { Answer = 2 };

    // Each one would move the sum off 5 if it were added.
    readonly CountingNavCount[] _hidden =
    [
        new("RefusedPermission") { Answer = 7 },
        new("ClosedPage") { Answer = 7 },
        new("GoneChild") { Answer = 7 },
        new("Arranged") { Answer = 7 }
    ];

    readonly CountingNavCount[] _uncounted =
    [
        new("External") { Answer = 7 },
        new("Act") { Answer = 7 }
    ];

    BunitNavigationManager Navigation
    {
        get { return (BunitNavigationManager)Services.GetRequiredService<NavigationManager>(); }
    }

    IRenderedComponent<NsNavMenu> RenderMenu()
    {
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
        Services.AddSingleton(new StringCatalog([]));
        Services.AddSingleton<LanguageProvider>();
        Services.AddSingleton<MetadataProvider>();
        Services.AddSingleton<StringManager>();
        Services.AddSingleton(new RouteTable(typeof(NsNavMenuGroupCountTests).Assembly, []));
        Services.AddSingleton<ILoggerFactory, NullLoggerFactory>();
        Services.AddSingleton(typeof(ILogger<>), typeof(Logger<>));
        Services.AddScoped<PageGate>();
        Services.AddScoped<NavMenu>();
        Services.AddSingleton<Mediator>(_mediator);
        Services.AddSingleton<INavMenuContributor>(new FixedNavContributor(
            new NavMenuItem
            {
                Name = "Desk",
                Items =
                [
                    new NavMenuItem { Name = "Tickets", PageType = typeof(GroupCountTicketsProbePage), Weight = 1 },
                    new NavMenuItem
                    {
                        Name = "Monitoring",
                        Weight = 2,
                        Items = [new NavMenuItem { Name = "Alerts", PageType = typeof(GroupCountAlertsProbePage) }]
                    },
                    NavMenuItem.Separator(3),
                    new NavMenuItem
                    {
                        Name = "RefusedPermission",
                        PageType = typeof(GroupCountTicketsProbePage),
                        Permission = typeof(CounterRead),
                        Weight = 4
                    },
                    new NavMenuItem { Name = "ClosedPage", PageType = typeof(PermittedCounterProbePage), Weight = 5 },
                    new NavMenuItem
                    {
                        Name = "GoneGroup",
                        Weight = 6,
                        Items = [new NavMenuItem { Name = "GoneChild", PageType = typeof(PermittedCounterProbePage) }]
                    },
                    new NavMenuItem { Name = "Arranged", PageType = typeof(GroupCountTicketsProbePage), Visible = false, Weight = 7 },
                    new NavMenuItem { Name = "External", Url = "https://example.com/status", Weight = 8 },
                    new NavMenuItem { Name = "Act", Command = () => Task.CompletedTask, Weight = 9 }
                ]
            }));
        Services.AddSingleton<INavMenuCount>(_tickets);
        Services.AddSingleton<INavMenuCount>(_alerts);

        foreach (var count in _hidden.Concat(_uncounted))
        {
            Services.AddSingleton<INavMenuCount>(count);
        }

        JSInterop.Mode = JSRuntimeMode.Loose;

        // The session holds OwnRead and not CounterRead, as NsNavMenuHiddenCountTests has it.
        Services.RemoveAll<IAuthorizationService>();
        Services.RemoveAll<IAuthorizationPolicyProvider>();
        Services.RemoveAll<AuthenticationStateProvider>();
        Services.AddAuthorizationCore();
        Services.AddSingleton<IAuthorizationPolicyProvider, MessagePolicyProvider>();
        Services.AddSingleton<IAuthorizationHandler>(new GrantedMessages(typeof(OwnRead)));
        Services.AddSingleton<AuthenticationStateProvider>(new ProbeAuthenticationStateProvider());

        return Render<NsNavMenu>();
    }

    // The number on a group's own row — its header button — and never one drawn by an entry
    // the group holds, which the vendor keeps in the markup while the group is collapsed.
    static IReadOnlyList<IElement> GroupNumbers(IRenderedComponent<NsNavMenu> menu, string group)
    {
        return menu.FindAll(".mud-nav-group > .mud-nav-link")
            .Where(row => row.TextContent.Contains(group, StringComparison.Ordinal))
            .SelectMany(row => row.QuerySelectorAll(".ns-nav-count"))
            .ToList();
    }

    /// <summary>AC1: Tickets 3 beside it, Alerts 2 a level deeper, and «5» on the collapsed
    /// group's row, wearing an entry's count.</summary>
    [Fact]
    public void ACollapsedGroupShowsTheSumOfItsDrawnEntries()
    {
        var menu = RenderMenu();

        menu.WaitForAssertion(() => Assert.Equal("5", Assert.Single(GroupNumbers(menu, "Desk")).TextContent));
    }

    /// <summary>AC2: open, the group's row says nothing and each entry says its own.</summary>
    [Fact]
    public void AnExpandedGroupShowsNoNumber()
    {
        var menu = RenderMenu();

        menu.WaitForAssertion(() => Assert.Single(GroupNumbers(menu, "Desk")));

        Navigation.NavigateTo("/group-count/alerts");

        menu.WaitForAssertion(() => Assert.Empty(GroupNumbers(menu, "Desk")));
        Assert.Empty(GroupNumbers(menu, "Monitoring"));

        var numbers = menu.FindAll(".ns-nav-entry .ns-nav-count").Select(count => count.TextContent).ToList();

        Assert.Equal(["3", "2"], numbers);
    }

    /// <summary>AC3: nothing waiting under the group draws no number on it.</summary>
    [Fact]
    public async Task AZeroSumShowsNoNumber()
    {
        var menu = RenderMenu();

        menu.WaitForAssertion(() => Assert.Single(GroupNumbers(menu, "Desk")));

        _tickets.Answer = 0;
        _alerts.Answer = 0;

        await _mediator.Publish(new NavMenuCountsChanged());

        menu.WaitForAssertion(() => Assert.Equal(2, _tickets.Calls));
        menu.WaitForAssertion(() => Assert.Empty(GroupNumbers(menu, "Desk")));
        Assert.Empty(menu.FindAll(".ns-nav-count"));
    }

    /// <summary>AC4: a door refused, closed, arranged away or under a group that went adds
    /// nothing — and is never asked, so its 7 cannot reach the sum by any road.</summary>
    [Fact]
    public void AHiddenEntryAddsNothingToTheSum()
    {
        var menu = RenderMenu();

        menu.WaitForAssertion(() => Assert.Equal("5", Assert.Single(GroupNumbers(menu, "Desk")).TextContent));

        Assert.All(_hidden, count => Assert.Equal(0, count.Calls));
    }

    /// <summary>AC5: the group follows a recount, and the recount is the only ask — the sum is
    /// read from what the drawer already holds.</summary>
    [Fact]
    public async Task TheGroupNumberFollowsNavMenuCountsChanged()
    {
        var menu = RenderMenu();

        menu.WaitForAssertion(() => Assert.Equal("5", Assert.Single(GroupNumbers(menu, "Desk")).TextContent));

        Assert.Equal(1, _tickets.Calls);
        Assert.Equal(1, _alerts.Calls);

        _alerts.Answer = 6;

        await _mediator.Publish(new NavMenuCountsChanged());

        menu.WaitForAssertion(() => Assert.Equal("9", Assert.Single(GroupNumbers(menu, "Desk")).TextContent));

        Assert.Equal(2, _tickets.Calls);
        Assert.Equal(2, _alerts.Calls);
    }

    /// <summary>K2: a separator, an external link and a command entry carry no count, so a
    /// number registered against their names is neither asked nor summed.</summary>
    [Fact]
    public void ASeparatorLinkOrCommandAddsNothing()
    {
        var menu = RenderMenu();

        menu.WaitForAssertion(() => Assert.Equal("5", Assert.Single(GroupNumbers(menu, "Desk")).TextContent));

        Assert.All(_uncounted, count => Assert.Equal(0, count.Calls));
        Assert.Contains("ns-nav-divider", menu.Markup);
    }
}
