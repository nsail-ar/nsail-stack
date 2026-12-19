// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using MudBlazor;

namespace NSail.Components;

// The vendor's date picker with the one write it keeps to itself: its box text, set without
// being read back as a date. It rewrites its text from a date only when one is handed in, so a
// typed date that parsed stays in the digits it was typed in; the date fields call this when the
// box is left, never per keystroke (fields.md, Dates).
sealed class DateBox : MudDatePicker
{
    public Task Shape(string text)
    {
        return SetTextAsync(text, callback: false);
    }
}
