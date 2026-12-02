// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Api;

// A slot's browser check: whether Playwright's Chromium launched there as a seat's suite would launch
// it. State is `ok`, `failed` (no build round starts on the slot; Error holds the last lines of the launch,
// followed by those of the `install chromium` that could not bring its revision) or `unchecked` (nothing was launched: no
// Playwright library is built in the slot yet, or Error says why).
public sealed class SlotBrowser
{
    public const string Ok = "ok";
    public const string Failed = "failed";
    public const string Unchecked = "unchecked";

    public required int Slot { get; init; }
    public required string State { get; init; }
    public string? Error { get; init; }
    public DateTimeOffset At { get; init; }

    public override string ToString()
    {
        return Error is { Length: > 0 } error ? $"slot-{Slot}: {State} — {error}" : $"slot-{Slot}: {State}";
    }
}
