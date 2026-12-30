// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>One untimed entry of a time grid: it belongs to a day and to no hour.</summary>
/// <param name="Label">What the entry says, on one line cut where its day ends.</param>
public sealed record NsTimeGridItem(DateOnly Day, string Label)
{
    /// <summary>The entry's own colour, written only if <see cref="NsColorText"/> takes it; null wears the house's.</summary>
    public string? Color { get; init; }

    /// <summary>What hovering the entry says; the label in full when null.</summary>
    public string? Tooltip { get; init; }
}
