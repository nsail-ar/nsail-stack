// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// An open red the product's next release job takes from where it stands: the reader already checked that
// nothing holds it. Sha is its fix on the default branch, null while there is none.
public sealed record ReleaseCandidate(int Story, string Workflow, string? Sha);
