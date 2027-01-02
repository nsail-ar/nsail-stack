// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using MudBlazor.Services;

namespace NSail.Components;

// The vendor's tabs with two moves it keeps to itself. It scrolls its strip to the tab that shows
// and to no other, and it takes its arrows back only once the tabs fit the room those arrows leave,
// so a strip that was ever too narrow keeps them at a width its tabs fit without them.
sealed class TabStrip : MudTabs
{
    const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    // Private; MudVendorContractTests pins the names.
    static readonly MethodInfo? ScrollToItem = typeof(MudTabs).GetMethod("ScrollToItem", Private);
    static readonly MethodInfo? SetScrollability = typeof(MudTabs).GetMethod("SetScrollabilityStates", Private);
    static readonly FieldInfo? ShowsArrows = typeof(MudTabs).GetField("_showScrollButtons", Private);
    static readonly FieldInfo? TabsWidth = typeof(MudTabs).GetField("_allTabsSize", Private);
    static readonly FieldInfo? Row = typeof(MudTabs).GetField("_tabsInnerSize", Private);
    static readonly FieldInfo? Sizes = typeof(MudTabs).GetField("_resizeObserver", Private);

    /// <summary>Scrolls the strip to a tab without showing its panel.</summary>
    public void Reveal(MudTabPanel tab)
    {
        ScrollToItem?.Invoke(this, [tab, false]);
        SetScrollability?.Invoke(this, null);

        StateHasChanged();
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        await base.OnAfterRenderAsync(firstRender);

        if (ShowsArrows?.GetValue(this) is true && FitsWithoutArrows())
        {
            ShowsArrows.SetValue(this, false);

            StateHasChanged();
        }
    }

    // In whole pixels, as the vendor compares them.
    bool FitsWithoutArrows()
    {
        return TabsWidth?.GetValue(this) is double tabs
            && tabs > 0
            && Row?.GetValue(this) is ElementReference row
            && Sizes?.GetValue(this) is IResizeObserver sizes
            && (int)tabs <= (int)sizes.GetWidth(row);
    }
}
