// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>What a timeline's scale names, and with it how narrow its days are.</summary>
public enum NsTimelineScale
{
    /// <summary>Every day, under its month.</summary>
    Days,

    /// <summary>Every week by its first day, a Monday, under its month.</summary>
    Weeks,

    /// <summary>The months alone. No item moves by drag.</summary>
    Months,
}
