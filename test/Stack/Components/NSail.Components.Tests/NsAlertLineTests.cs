// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using Bunit;
using Microsoft.Extensions.DependencyInjection;
using MudBlazor.Services;
using NSail.Components.Tests.Fixtures;

namespace NSail.Components.Tests;

/// <summary>nsail#5453 — an alert's severity icon sits on the centre of its message's first line,
/// and an action on that line (an NsLink, worded or glyph-only, or an NsButton) neither lowers
/// the words nor makes the strip taller than one line. bUnit lays out no box, so the geometry is
/// read off the stylesheet (TouchTargetFloorTests does the same); what it draws on a real screen
/// is a product's browser walk.</summary>
public sealed class NsAlertLineTests : BunitContext
{
    const string Line = "--ns-alert-line: 1.25rem;";
    const string Inset = "--ns-alert-inset: 9px;";

    // The tallest face an action can wear on the line: the vendor's medium icon button (24px
    // glyph, 12px padding), above the coarse pointer's 44px floor.
    const double TallestFacePx = 48;

    public NsAlertLineTests()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddMudServices(config => config.PopoverOptions.CheckForPopoverProvider = false);
        Services.AddComponentServices();
        Services.AddScoped<MudBlazor.IKeyInterceptorService, NoopKeyInterceptorService>();
    }

    [Fact]
    public void The_icon_box_is_the_message_line_with_its_inset_and_centres_the_glyph_in_it()
    {
        var css = HouseStylesheet.Read();

        var alert = Declarations(css, ".mud-alert");
        Assert.Contains(Line, alert);
        Assert.Contains(Inset, alert);

        var message = Declarations(css, ".mud-alert-message");
        Assert.Contains("padding-block: var(--ns-alert-inset);", message);
        Assert.Contains("line-height: var(--ns-alert-line);", message);

        var icon = Declarations(css, ".mud-alert-icon");
        Assert.Contains("padding-block: 0;", icon);
        Assert.Contains("height: calc(var(--ns-alert-line) + 2 * var(--ns-alert-inset));", icon);
        Assert.Contains("align-items: center;", icon);
    }

    // The icon box is one line tall and starts where the row starts, so a message of several
    // lines, or a stack of them, keeps its icon on the first. Centring the row would put it on
    // the middle of the block; the start comes from the vendor, and the house leaves it there.
    [Fact]
    public void The_icon_stays_on_the_first_line_of_a_taller_message()
    {
        var css = HouseStylesheet.Read();

        Assert.Contains(".mud-alert-position{flex:1;display:flex;align-items:start", VendorStylesheet.Read());
        Assert.DoesNotMatch(@"\.mud-alert-position\s*[,{]", css);
        Assert.DoesNotContain(Declarations(css, ".mud-alert-icon"), declaration => declaration.StartsWith("align-self", StringComparison.Ordinal));
        Assert.DoesNotContain(Declarations(css, ".mud-alert-icon"), declaration => declaration.StartsWith("min-height", StringComparison.Ordinal));
    }

    [Fact]
    public void An_action_on_the_line_centres_on_it_and_lends_it_no_height()
    {
        var css = HouseStylesheet.Read();

        var action = Declarations(css,
            ".mud-alert-message > :is(.mud-button-root, .ns-link),\n" +
            ".mud-alert-message > :is(.ns-link-intercept, .ns-link-leaves) > :is(.mud-button-root, .ns-link)");

        Assert.Contains("vertical-align: middle;", action);

        // Each margin has to swallow the half of the tallest face that stands past the line, or
        // that face would still raise the line box under it.
        var margin = Regex.Match(string.Join('\n', action), @"margin-block: -(?<rem>[\d.]+)rem;");
        Assert.True(margin.Success, "the action's negative block margin is gone.");

        var linePx = Rem(Line) * 16;
        Assert.True(double.Parse(margin.Groups["rem"].Value, System.Globalization.CultureInfo.InvariantCulture) * 16 >= (TallestFacePx - linePx) / 2);
    }

    // The face keeps its box and is drawn over the strip's own room: the message's inset and the
    // vendor's padding above and below have to hold the tallest of them, or it would spill past
    // the alert's edge.
    [Fact]
    public void The_strip_holds_the_tallest_face_without_growing()
    {
        var vendor = VendorStylesheet.Read();

        Assert.Contains(".mud-alert{display:flex;padding:6px 16px;", vendor);

        var linePx = Rem(Line) * 16;
        Assert.True(linePx + 2 * (9 + 6) >= TallestFacePx);
    }

    // The selector above only reaches what a real alert renders as the message's own child: the
    // button straight inside, the link through a wrapper laid out as display:contents.
    [Fact]
    public void Each_action_face_renders_where_the_selector_reaches_it()
    {
        var cut = Render<NsAlert>(p => p
            .Add(x => x.Severity, NsSeverity.Success)
            .AddChildContent<NsButton>(b => b.Add(x => x.Label, "Reintentar")));

        Assert.NotNull(cut.Find(".mud-alert-message > .mud-button-root"));

        Assert.Equal("mud-button-root", LinkFace(NsBreakpoint.Never));
        Assert.Equal("ns-link", LinkFace(NsBreakpoint.Always));
        Assert.Contains(".ns-link-intercept,\n.ns-link-leaves {\n    display: contents;", HouseStylesheet.Read());
    }

    /// <summary>Which of the selector's two faces the link draws under the wrapper that is the
    /// message's own child.</summary>
    string LinkFace(NsBreakpoint breakpoint)
    {
        var cut = Render<NsAlert>(p => p
            .Add(x => x.Severity, NsSeverity.Success)
            .AddChildContent<NsLink>(l => l
                .Add(x => x.Href, "/ventas/153/imprimir")
                .Add(x => x.Icon, NsIcons.Print)
                .Add(x => x.Label, "Imprimir")
                .Add(x => x.Breakpoint, breakpoint)));

        var wrapper = cut.Find(".mud-alert-message > span");
        Assert.True(wrapper.ClassList.Contains("ns-link-intercept") || wrapper.ClassList.Contains("ns-link-leaves"));

        var face = Assert.Single(wrapper.Children);

        return new[] { "mud-button-root", "ns-link" }.Single(face.ClassList.Contains);
    }

    static double Rem(string declaration)
    {
        return double.Parse(Regex.Match(declaration, @"([\d.]+)rem").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>The trimmed declarations of the one rule written against exactly this selector.
    /// Fails on a stylesheet that no longer carries it rather than passing on its absence.</summary>
    static string[] Declarations(string css, string selector)
    {
        var rules = Regex.Matches(css, @"(?:^|\n)" + Regex.Escape(selector) + @" \{\n(?<body>[^}]*)\}");

        Assert.True(rules.Count == 1, $"ns-mud.css carries {rules.Count} rules for '{selector}', not one.");

        return rules[0].Groups["body"].Value
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToArray();
    }
}
