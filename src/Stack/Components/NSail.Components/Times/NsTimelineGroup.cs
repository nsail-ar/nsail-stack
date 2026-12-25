// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>Items under one header. A null or blank label draws no header row.</summary>
public sealed record NsTimelineGroup(string? Label, IReadOnlyList<NsTimelineItem> Items);
