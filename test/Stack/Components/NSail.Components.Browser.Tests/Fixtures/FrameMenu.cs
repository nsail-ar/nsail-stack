// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Components;

namespace NSail.Components.Browser.Tests.Fixtures;

/// <summary>Entries enough to scroll the menu of <see cref="FrameScreen"/> in a window of the
/// default height.</summary>
sealed class FrameMenu : INavMenuContributor
{
    public Task<IReadOnlyList<NavMenuItem>> GetItems()
    {
        IReadOnlyList<NavMenuItem> items =
        [
            .. Enumerable.Range(0, 30).Select(i => new NavMenuItem { Name = $"Entry{i}", Label = $"Entry {i}", Url = $"/entry/{i}", Weight = i }),
        ];

        return Task.FromResult(items);
    }
}
