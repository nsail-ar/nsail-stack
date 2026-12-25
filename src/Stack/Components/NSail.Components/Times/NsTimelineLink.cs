// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>A line from the end of one item to the start of another, both named by id.</summary>
public sealed record NsTimelineLink(string From, string To, NsTimelineLinkStyle Style = NsTimelineLinkStyle.Solid);
