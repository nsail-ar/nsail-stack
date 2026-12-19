// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

// One rule for every presenter of an act, so the row strip and the kebab it folds into never
// disagree about the same item. The intention is the act's own word (NsAs.Danger); the glyph is
// read beside it because every Delete in the house already passes NsIcons.Delete
// (GetAction(Delete, row, NsIcons.Delete)), so those call sites reach it with nothing to set.
// Severity is the tone of a state and never marks an act as one that destroys (ui/actions.md).
static class Destructive
{
    internal static bool Is(ActionItem item)
    {
        return item.As == NsAs.Danger || item.Icon == NsIcons.Delete;
    }
}
