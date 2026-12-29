// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>A drop: the item dragged and the day its first day was dropped on.</summary>
public readonly record struct NsTimelineMove(NsTimelineItem Item, DateOnly Day);
