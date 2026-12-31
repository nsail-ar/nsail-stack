// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>Items under one header. A null or blank label draws no header row, and such a group
/// does not fold.</summary>
public sealed record NsTimelineGroup(string? Label, IReadOnlyList<NsTimelineItem> Items)
{
    /// <summary>What the caller knows the group by when its fold is asked for; the timeline does not read it.</summary>
    public string? Id { get; init; }

    /// <summary>Draws one bar on the header's row, from the first day of the items to their last,
    /// in place of their rows. Counts only where the timeline's OnFold is listened to and the
    /// group has items.</summary>
    public bool Folded { get; init; }

    /// <summary>The folded bar's own colour, written only if <see cref="NsColorText"/> takes it; null wears the house's.</summary>
    public string? Color { get; init; }

    /// <summary>What hovering the folded bar says, domain text supplied by the caller; null says the label.</summary>
    public string? Tooltip { get; init; }
}
