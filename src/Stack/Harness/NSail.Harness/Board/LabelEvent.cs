// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Board;

// One label put on a story (On) or taken off it, by whom and when, as the board dated it. By is empty
// when the board no longer knows who.
public sealed record LabelEvent(string Label, bool On, string By, DateTimeOffset At);
