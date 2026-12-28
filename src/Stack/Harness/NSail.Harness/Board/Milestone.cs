// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Board;

// A group of issues with a date, as the board keeps it (on GitHub, a milestone): its number there, its
// title, whether it is open, when it is due and how many issues wear it, open or closed.
public sealed record Milestone(int Number, string Title, bool Open = true, DateTimeOffset? Due = null, int Issues = 0);
