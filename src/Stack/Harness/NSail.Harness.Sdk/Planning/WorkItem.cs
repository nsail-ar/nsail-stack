// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// Story is the story the item moves (for Review, the story of the PR); Pr is set for Review.
// Tier says which rung of the order planned it: andon, bug, release, red, round, review, qa, stalled, analyze, p1, epic, rest.
// PrRepo is the repository the PR lives in (the default one, or another a story was built in), when the item rounds a PR;
// a Gate or a Review names it only when it is not the default one (a Gated repository's).
// A Release names its product's button (Workflow, `release-web.yml`) and, when a red fix sent it, the fix's story.
// Sha is the head a round's PR was planned on, or the head of main a Main gate judges.
// Worker names the worker (Harness:Workers) that planned it, when workers plan.
// A Ship names the release (Tag, `web/v1.2.0`) whose stories it moves to Released. A Watch, a Standup or a Packages is its worker.
// Browserless: a Release whose suite opens no browser (the integration tests), so it takes no browser turn.
// Ahead: for a Gate of a head for the default branch, the approved heads before it in the merge queue (`pr-sha,pr-sha`), which
// its gate merges first, so the head's green stands once they land.
// Suites: a Gate that runs every browser suite whole (a pin's with no verdict at its head, its worker
// running no Command, on a machine that runs every browser suite of the fleet), so it holds a browser
// and a suite's build turn as a cut's suite does.
// PastLimit: a Dev with no PR that is no new work, so the machine's limit on its building stories does not hold it: a red's fix,
// which its Tier does not tell when it wears `bug`, or the carry of a fix its line already holds.
public sealed record WorkItem(WorkKind Kind, int? Story, int? Pr, string Tier, string Why, string? Workflow = null, string? Sha = null, string? PrRepo = null, string? Worker = null, string? ProductName = null, string? Tag = null, bool Browserless = false, string? Ahead = null, bool Suites = false, bool PastLimit = false)
{
    // What a Release's rehearsal says of itself (its Why): its suite on main's head, stopping at the verdict.
    public const string Rehearsal = "rehearsal";

    // A Gate's or a Review's word for another repository than the default: `framework `.
    string Elsewhere => PrRepo is { } repo ? $"{repo.Split('/')[^1]} " : "";

    // The product a release cuts, lowercase: its worker's, else read off its button (`release-web.yml`).
    public string? Product => ProductName?.ToLowerInvariant() ?? (Workflow is null ? null : Path.GetFileNameWithoutExtension(Workflow)["release-".Length..]);

    public override string ToString()
    {
        return Kind switch
        {
            WorkKind.Release when Why == Rehearsal => $"rehearsal {Product}",
            WorkKind.Release => $"release {Product} ({Why})",
            WorkKind.Ship => $"ship {Tag}",
            WorkKind.Watch => $"watch {Worker}",
            WorkKind.Standup => $"standup {Worker}",
            WorkKind.Packages => $"packages {Worker}",
            WorkKind.Review => $"review {Elsewhere}PR #{Pr} (story #{Story})",
            WorkKind.Gate => Story is null ? $"gate PR #{Pr} ({Why})" : $"gate {Elsewhere}PR #{Pr} (story #{Story})",
            WorkKind.Main => $"gate main at {Sha?[..Math.Min(8, Sha.Length)]}",
            WorkKind.Qa => Story is { } s ? $"qa #{s}" : "qa drain",
            _ => $"{Kind.ToString().ToLowerInvariant()} #{Story} ({Why})",
        };
    }
}
