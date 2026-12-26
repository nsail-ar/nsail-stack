// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// An open PR of the crew that names no story and is neither a pin's nor a merge-back: no worker takes
// it. OpenedAt is null when the read had no date; Said, whether a harness of the fleet already said so on it.
public sealed record UnlinkedPr(string Repo, int Number, string Title, string Head, DateTimeOffset? OpenedAt, bool Said);
