// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// Who holds a pause, logged beside its reason: the log store receives no text from a record
// (LogScrubber), so the kind is what tells a reader there why the Harness stands.
public enum PauseKind
{
    Hand,
    Ops,
    SharedStep,
    Restart,
}
