// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;
using NSail.Tones;

namespace NSail.Components.Tests;

/// <summary>A chip names a value; given a severity it names a state, tinted — or filled when
/// Solid — and given an Href the whole chip is its link; given a Tooltip its name says the
/// sentence after the text.</summary>
public sealed class NsChipTests : BunitContext
{
    public NsChipTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
    }

    [Fact]
    public void A_chip_with_no_severity_is_the_neutral_filled_chip()
    {
        var cut = Render<NsChip>(p => p.Add(c => c.Text, "Rol"));

        Assert.Contains("mud-chip-filled", cut.Markup);
        Assert.DoesNotContain("mud-chip-color-error", cut.Markup);
    }

    [Fact]
    public void A_chip_with_a_severity_wears_its_tint_and_not_a_fill()
    {
        var cut = Render<NsChip>(p => p
            .Add(c => c.Text, "Modo de prueba")
            .Add(c => c.Severity, NsSeverity.Error));

        Assert.Contains("mud-chip-text", cut.Markup);
        Assert.Contains("mud-chip-color-error", cut.Markup);
        Assert.DoesNotContain("mud-chip-filled", cut.Markup);
    }

    /// <summary>nsail#5472 AC2: the soft tint is tonal — it carries the state's status class, so
    /// its ink is the leaned one a status word wears; the filled face and the neutral chip do not.</summary>
    [Theory]
    [InlineData(NsSeverity.Info, "ns-status-info")]
    [InlineData(NsSeverity.Success, "ns-status-success")]
    [InlineData(NsSeverity.Warning, "ns-status-warning")]
    [InlineData(NsSeverity.Error, "ns-status-error")]
    public void A_tinted_chip_wears_the_tone_of_its_severity(NsSeverity severity, string expected)
    {
        var tinted = Render<NsChip>(p => p.Add(c => c.Text, "Modo prueba").Add(c => c.Severity, severity)).Find(".mud-chip");
        var solid = Render<NsChip>(p => p.Add(c => c.Text, "Modo prueba").Add(c => c.Severity, severity).Add(c => c.Solid, true)).Find(".mud-chip");
        var neutral = Render<NsChip>(p => p.Add(c => c.Text, "Rol")).Find(".mud-chip");

        Assert.Contains("ns-chip-tone", tinted.ClassList);
        Assert.Contains(expected, tinted.ClassList);
        Assert.DoesNotContain("ns-chip-tone", solid.ClassList);
        Assert.DoesNotContain("ns-chip-tone", neutral.ClassList);
    }

    /// <summary>nsail#5472 AC2: the tonal chip's ink stands on a ground already graded for it —
    /// the raw severity at BrandTone.RowWashPointed over the surface, which
    /// BrandThemeContrastTests clears every status ink on — opaque, so the chip reads alike on
    /// any ground, and outlined in its hue; each severity hands the chip its own hue.</summary>
    [Fact]
    public void The_stylesheet_paints_the_tonal_chip_on_a_graded_ground()
    {
        var css = ReadStylesheet().ReplaceLineEndings("\n");
        var pointed = Math.Round(BrandTone.RowWashPointed * 100, 4).ToString(CultureInfo.InvariantCulture);

        Assert.Matches(
            @"\.mud-chip\.mud-chip-text\.ns-chip-tone\s*\{[^}]*color:\s*var\(--ns-status-color\);"
            + $@"[^}}]*background-color:\s*color-mix\(in srgb, var\(--ns-chip-hue\) {pointed}%, var\(--mud-palette-surface\)\);"
            + @"[^}]*border:\s*1px solid color-mix\(in srgb, var\(--ns-chip-hue\) \d+%, var\(--mud-palette-surface\)\);",
            css);
        Assert.Matches(
            @"\.ns-chip-tone\.mud-clickable:hover:not\(\.mud-disabled\),[^{]*\{[^}]*"
            + $@"background-color:\s*color-mix\(in srgb, var\(--ns-chip-hue\) {pointed}%, var\(--mud-palette-surface\)\);",
            css);

        foreach (var severity in new[] { "info", "success", "warning", "error" })
        {
            Assert.Contains($".mud-chip.ns-chip-tone.ns-status-{severity} {{\n    --ns-chip-hue: var(--mud-palette-{severity});\n}}", css);
        }
    }

    /// <summary>nsail#5472 AC2: the tonal chip's pointer and focus rules hang off the vendor's
    /// mark of a chip that acts, so a linked chip must wear it.</summary>
    [Fact]
    public void A_linked_tinted_chip_wears_the_mark_its_pointer_rule_reads()
    {
        var linked = Render<NsChip>(p => p
            .Add(c => c.Text, "Modo prueba")
            .Add(c => c.Severity, NsSeverity.Warning)
            .Add(c => c.Href, "/settings/test-mode")).Find(".mud-chip");

        Assert.Contains("ns-chip-tone", linked.ClassList);
        Assert.Contains("mud-clickable", linked.ClassList);
    }

    [Fact]
    public void A_solid_chip_wears_its_severity_as_the_filled_face()
    {
        var cut = Render<NsChip>(p => p
            .Add(c => c.Text, "Modo de prueba")
            .Add(c => c.Severity, NsSeverity.Warning)
            .Add(c => c.Solid, true));

        Assert.Contains("mud-chip-filled", cut.Markup);
        Assert.Contains("mud-chip-color-warning", cut.Markup);
        Assert.DoesNotContain("mud-chip-text", cut.Markup);
    }

    [Fact]
    public void A_chip_with_an_href_is_an_anchor_to_it()
    {
        var cut = Render<NsChip>(p => p
            .Add(c => c.Text, "Modo de prueba")
            .Add(c => c.Href, "/settings/test-mode"));

        Assert.Equal("/settings/test-mode", cut.Find("a").GetAttribute("href"));
    }

    [Fact]
    public void A_chip_with_a_tooltip_is_named_by_its_text_and_then_the_sentence()
    {
        var cut = Render<NsChip>(p => p
            .Add(c => c.Text, "Rol")
            .Add(c => c.Tooltip, "Asignado por el administrador")
            .Add(c => c.Href, "/roles"));

        Assert.Equal("Rol: Asignado por el administrador", cut.Find("a").GetAttribute("aria-label"));
    }

    [Fact]
    public void A_sentence_that_opens_with_the_text_is_the_whole_name()
    {
        var cut = Render<NsChip>(p => p
            .Add(c => c.Text, "Modo prueba")
            .Add(c => c.Tooltip, "Modo prueba: los cobros, las facturas y los mensajes no son reales")
            .Add(c => c.OnClose, () => { }));

        Assert.Equal("Modo prueba: los cobros, las facturas y los mensajes no son reales",
            cut.Find(".mud-chip").GetAttribute("aria-label"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Rol")]
    public void A_chip_with_no_sentence_beyond_its_text_keeps_its_bare_text_as_its_name(string? tooltip)
    {
        var cut = Render<NsChip>(p => p
            .Add(c => c.Text, "Rol")
            .Add(c => c.Tooltip, tooltip));

        Assert.False(cut.Find(".mud-chip").HasAttribute("aria-label"));
        Assert.False(cut.Find(".mud-chip").HasAttribute("role"));
        Assert.Equal("Rol", cut.Find(".mud-chip").TextContent.Trim());
    }

    /// <summary>A name on the vendor's bare div is one no browser computes: with no Href the
    /// chip is a group, the role that takes it; an anchor is a link and keeps its own.</summary>
    [Fact]
    public void A_chip_with_no_href_is_a_group_so_its_name_is_computed()
    {
        var plain = Render<NsChip>(p => p
            .Add(c => c.Text, "Modo prueba")
            .Add(c => c.Tooltip, "Modo prueba: los cobros no son reales"))
            .Find(".mud-chip");

        var linked = Render<NsChip>(p => p
            .Add(c => c.Text, "Modo prueba")
            .Add(c => c.Tooltip, "Modo prueba: los cobros no son reales")
            .Add(c => c.Href, "/settings/test-mode"))
            .Find(".mud-chip");

        Assert.Equal("DIV", plain.TagName);
        Assert.Equal("group", plain.GetAttribute("role"));
        Assert.Equal("Modo prueba: los cobros no son reales", plain.GetAttribute("aria-label"));
        Assert.Equal("A", linked.TagName);
        Assert.False(linked.HasAttribute("role"));
    }

    [Fact]
    public void A_chip_declares_that_a_tap_opens_its_whisper()
    {
        var cut = Render<NsChip>(p => p
            .Add(c => c.Text, "Modo prueba")
            .Add(c => c.Tooltip, "Modo prueba: los cobros no son reales"));

        Assert.True(cut.Find(".mud-chip").HasAttribute("data-ns-whisper-tap"));
    }

    /// <summary>The stylesheet's half of the tap, which no render can show: the tapped bubble
    /// alone takes hits, so its link can be reached, and the link fills the bubble, so a finger
    /// in its padding reaches the link rather than closing the sentence.</summary>
    [Fact]
    public void The_stylesheet_lets_the_tapped_bubble_alone_take_a_finger()
    {
        var css = ReadStylesheet().ReplaceLineEndings("\n");

        Assert.Contains(".ns-whisper {", css);
        Assert.Contains("    pointer-events: none;\n    z-index: var(--mud-zindex-tooltip);", css);
        Assert.Contains(".ns-whisper.ns-whisper-tap {\n    pointer-events: auto;", css);
        Assert.Contains(".ns-whisper-tap a {\n    display: flex;\n    align-items: center;\n    margin: -4px -8px;\n    padding: 4px 8px;", css);
    }

    /// <summary>The script's half of the tap, which no render can run: touch is the press's
    /// pointerType, a finger's enter never arms the dwell, the close button is never the tap,
    /// and the tap asks the same double-cartel rule the dwell asks.</summary>
    [Fact]
    public void The_script_reads_the_tap_from_the_press_and_never_from_the_close_button()
    {
        var script = ReadSource("src/Stack/BaseServices/NSail.BaseServices.WebApp/wwwroot/ns.js").ReplaceLineEndings("\n");

        Assert.Contains("const WHISPER_TAP_SELECTOR = \"[data-ns-whisper-tap]\";", script);
        Assert.Contains("target.closest(\".mud-chip-close-button\"))\n            return null;", script);
        Assert.Contains("return text.length > 0 && whisperAdds(el, text) ? el : null;", script);
        Assert.Contains("if (e.pointerType !== \"touch\")\n            armWhisper(e.target, false);", script);
        Assert.Contains("pressedByTouch = e.pointerType === \"touch\";", script);
    }

    static string ReadStylesheet()
    {
        return ReadSource("src/Stack/Components/NSail.Components.Mud/wwwroot/ns-mud.css");
    }

    static string ReadSource(string path)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NSail.sln")))
            {
                return File.ReadAllText(Path.Combine(directory.FullName, path));
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException($"NSail.sln was not found above {AppContext.BaseDirectory}.");
    }
}
