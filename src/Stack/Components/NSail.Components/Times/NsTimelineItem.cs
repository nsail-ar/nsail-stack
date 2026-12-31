// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>One row of a timeline: a bar from <see cref="Start"/> through <see cref="End"/>
/// inclusive, or a single-day mark on <see cref="Start"/>. The dates are the caller's; the
/// timeline computes none.</summary>
/// <param name="Id">What an <see cref="NsTimelineLink"/> names the item by, unique in the timeline.</param>
/// <param name="Label">The row's name, read beside the bar and as the bar's accessible name.</param>
public sealed record NsTimelineItem(string Id, string Label, DateOnly Start, DateOnly End)
{
    /// <summary>Draws the item as a mark on <see cref="Start"/> instead of a bar; End is ignored.</summary>
    public bool Mark { get; init; }

    /// <summary>The item's own colour, written only if <see cref="NsColorText"/> takes it; null wears the house's.</summary>
    public string? Color { get; init; }

    /// <summary>What hovering the bar says, domain text supplied by the caller.</summary>
    public string? Tooltip { get; init; }

    /// <summary>A person may drag the bar to another day, which the timeline reports and never applies.
    /// In <see cref="NsTimelineScale.Months"/> no bar moves, whatever this says.</summary>
    public bool Movable { get; init; }
}
