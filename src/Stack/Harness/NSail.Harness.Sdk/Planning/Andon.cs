// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// A product whose cut failed and has not shipped: the release takes the whole harness until it does.
// Story is the product's red story, Since when it was filed (null when the board does not say) and
// Waits what the release waits for now, in the Harness's own words. Title, Wait, Hold and Stage are
// the same as data a reader translates: the red story's title, which wait it is (the constants
// below), the hold label it wears when the wait is a hand, and its stage. RevertsAt is the cap: when,
// with no fix merged on main, the release job reverts the culprit there and cuts, two hours after
// the newest red; null while a fix is merged and its cut is due, or where the red was not read. AwaitsPr
// is the open PR of the red's own (`PR #n`, `nsail-stack PR #n`), proved before anything is reverted past
// RevertsAt; null with none, or one whose verdict is red. A report written before they existed reads
// them null.
public sealed record Andon(string Product, int Story, DateTimeOffset? Since, string Waits,
    string? Title = null, string? Wait = null, string? Hold = null, string? Stage = null, DateTimeOffset? RevertsAt = null, string? AwaitsPr = null)
{
    public const string Hand = "hand";
    public const string Cut = "cut";
    public const string Fix = "fix";
    public const string Builder = "builder";
    public const string Analysis = "analysis";
}

// A lit andon that stands still: none of the release's work to start or running and its red story in
// nobody's hands, since when.
public sealed record StandingAndon(string Product, int Story, DateTimeOffset Since);
