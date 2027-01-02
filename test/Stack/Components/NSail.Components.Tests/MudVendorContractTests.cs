// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using MudBlazor;
using MudBlazor.Services;

namespace NSail.Components.Tests;

/// <summary>What the Stack takes from MudBlazor without a compile-time check: the localizer keys
/// its components request (accessible names MudBlazor would otherwise show in English) and the
/// private fields and defaults NsAutocomplete and NsSelect rely on. Each requested key must exist
/// in MudBlazor's own resources and in both strings files; an upgrade that renames a key or the
/// field fails here.</summary>
public sealed class MudVendorContractTests
{
    // Keys requested by the Mud components the Stack renders; add a key when a component starts asking for it.
    static readonly string[] RequestedKeys =
    [
        "MudDataGridPager_RowsPerPage", "MudDataGridPager_InfoFormat", "MudDataGridPager_AllItems",
        "MudTablePager_FirstPage", "MudTablePager_PreviousPage", "MudTablePager_NextPage", "MudTablePager_LastPage",
        "MudTable_Loading", "MudTreeView_ExpandItem", "MudTreeView_CollapseItem", "MudNavGroup_ToggleExpand",
        "MudInput_Clear", "MudInput_Increment", "MudInput_Decrement",
        "MudSnackbar_Close", "MudAlert_Close", "MudDialog_Close", "MudChip_Close",
        "MudBaseDatePicker_Open", "MudBaseDatePicker_PrevMonth", "MudBaseDatePicker_NextMonth",
        "MudBaseDatePicker_PrevYear", "MudBaseDatePicker_NextYear", "MudTimePicker_Open",
        "MudColorPicker_Close", "MudColorPicker_GridView",
        "MudColorPicker_HideSwatches", "MudColorPicker_HueSlider", "MudColorPicker_ModeSwitch",
        "MudColorPicker_Open", "MudColorPicker_PaletteView", "MudColorPicker_ShowSwatches",
        "MudColorPicker_SpectrumView",
        "MudTabs_ScrollLeft", "MudTabs_ScrollRight", "MudTabs_ScrollUp", "MudTabs_ScrollDown",
    ];

    static HashSet<string> Keys(string file)
    {
        var assembly = typeof(NsMudLocalizer).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("." + file, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return document.RootElement.EnumerateObject().Select(p => p.Name).ToHashSet();
    }

    [Fact]
    public void Every_requested_mud_key_exists_in_MudBlazor()
    {
        var resources = new ResourceManager("MudBlazor.Resources.LanguageResource", typeof(MudAutocomplete<>).Assembly);

        var unknown = RequestedKeys.Where(k => resources.GetString(k, CultureInfo.InvariantCulture) is null).ToList();

        Assert.True(unknown.Count == 0, $"MudBlazor defines no: {string.Join(", ", unknown)}");
    }

    [Theory]
    [InlineData("strings.json")]
    [InlineData("strings.es.json")]
    public void Every_requested_mud_key_has_an_entry(string file)
    {
        var keys = Keys(file);

        var missing = RequestedKeys.Where(k => !keys.Contains("Mud." + k)).ToList();

        Assert.True(missing.Count == 0, $"{file} lacks: {string.Join(", ", missing)}");
    }

    [Fact]
    public void The_two_files_carry_the_same_keys()
    {
        var english = Keys("strings.json");
        var spanish = Keys("strings.es.json");

        var diff = english.Except(spanish).Concat(spanish.Except(english)).ToList();

        Assert.True(diff.Count == 0, $"Only in one file: {string.Join(", ", diff)}");
    }

    [Fact]
    public void MudAutocomplete_still_has_the_field_NsAutocomplete_writes()
    {
        var field = typeof(MudAutocomplete<object>).GetField("_skipNextEnterKeyUp", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(field);
        Assert.Equal(typeof(bool), field.FieldType);
    }

    [Theory]
    [InlineData("_selectedListItemIndex", typeof(int))]
    [InlineData("_enabledItemIndices", typeof(List<int>))]
    public void MudAutocomplete_still_has_the_rows_NsAutocomplete_reads(string name, Type type)
    {
        var field = typeof(MudAutocomplete<object>).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(field);
        Assert.True(type.IsAssignableFrom(field.FieldType));
    }

    // A focused lookup holding a value selects its reading (ui/fields.md): NsAutocomplete passes
    // nothing for it and takes the vendor's default.
    [Fact]
    public void MudAutocomplete_still_selects_its_text_on_focus()
    {
        Assert.True(new MudAutocomplete<object>().SelectOnActivation);
    }

    [Theory]
    [InlineData("_activeItemId", typeof(string))]
    [InlineData("_needsHighlightAfterRender", typeof(bool))]
    public void MudSelect_still_has_the_highlight_NsSelect_writes(string name, Type type)
    {
        var field = typeof(MudSelect<object>).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(field);
        Assert.Equal(type, field.FieldType);
    }

    [Fact]
    public void MudSelectItem_still_has_the_id_NsSelect_highlights_by()
    {
        var property = typeof(MudSelectItem<object>).GetProperty("ItemId", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(property);
        Assert.Equal(typeof(string), property.PropertyType);
    }

    [Fact]
    public void MudMenu_still_has_the_keyboard_opening_NsMenuBlock_spends()
    {
        var field = typeof(MudMenu).GetField("_lastInteractionWasKeyboard", BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(field);
        Assert.Equal(typeof(bool), field.FieldType);
    }

    [Theory]
    [InlineData("_menuItems", typeof(List<object>))]
    [InlineData("_registeredItems", typeof(HashSet<object>))]
    [InlineData("_focusedIndex", typeof(int))]
    [InlineData("_menuItemActivator", typeof(MudMenuItem))]
    public void MudMenu_still_has_the_row_count_a_departing_row_leaves(string name, Type type)
    {
        var field = typeof(MudMenu).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(field);
        Assert.Equal(type, field.FieldType);
    }

    [Theory]
    [InlineData("_showScrollButtons", typeof(bool))]
    [InlineData("_allTabsSize", typeof(double))]
    [InlineData("_tabsInnerSize", typeof(ElementReference))]
    [InlineData("_resizeObserver", typeof(IResizeObserver))]
    public void MudTabs_still_has_the_sizes_TabStrip_reads(string name, Type type)
    {
        var field = typeof(MudTabs).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(field);
        Assert.Equal(type, field.FieldType);
    }

    [Theory]
    [InlineData("ScrollToItem", new[] { typeof(MudTabPanel), typeof(bool) })]
    [InlineData("SetScrollabilityStates", new Type[0])]
    public void MudTabs_still_has_the_scroll_TabStrip_asks_for(string name, Type[] parameters)
    {
        var method = typeof(MudTabs).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic);

        Assert.NotNull(method);
        Assert.Equal(parameters, method.GetParameters().Select(p => p.ParameterType));
    }
}
