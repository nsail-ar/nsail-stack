// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// An open pin PR that waits on a red of its tests (PinBumps.Hold): since its first such red, and the
// stories it waits on — the one built on its branch, then the open stories that one waits on.
public sealed record HeldPin(int Pr, string Version, DateTimeOffset Since, IReadOnlyList<int> Stories);
