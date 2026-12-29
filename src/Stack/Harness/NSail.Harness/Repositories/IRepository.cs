// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Repositories;

// Where the code lives: branches, pull requests and what was said on them, the merge, and the
// repository's own switches (workflows, variables, commit statuses). The harness alone writes here.
public interface IRepository
{
    string Name { get; }

    // The branch stories land on: every slot starts from it, every PR goes onto it.
    string DefaultBranch { get; }

    // Where a workspace clones it from, and the git credential helper that reaches it (null: none needed).
    string CloneUrl { get; }
    string? CredentialHelper { get; }

    // Every open, non-draft PR, with the CI that runs outside the harness on its head.
    Task<IReadOnlyList<OpenPr>> OpenPrs(CancellationToken ct = default);

    // Every PR of the story in this repository in this state ("open" or "merged").
    Task<IReadOnlyList<PrRef>> PrsOf(int story, string state, CancellationToken ct = default);

    // Every merged PR with its description, whoever opened it and whatever it names.
    Task<IReadOnlyList<MergedPr>> MergedPrs(CancellationToken ct = default);

    Task<PullRequest> Pr(int number, CancellationToken ct = default);

    // Every review and comment on a PR, oldest first.
    Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default);

    // The login the harness writes as: its markers on a thread count, beside the fleet's (HarnessOptions.MarkerAuthors).
    Task<string> Login(CancellationToken ct = default);

    // A PR's files with their line counts, as `path (+a -d)`.
    Task<IReadOnlyList<string>> Files(int pr, CancellationToken ct = default);

    Task Comment(int pr, string body);

    // Opens a PR from this branch onto `onto` (the default branch when null) and returns its number.
    Task<int> CreatePr(string branch, string title, string body, CancellationToken ct = default, string? onto = null);

    Task ClosePr(int pr, string why, CancellationToken ct = default);

    // Makes an open PR merge into another branch.
    Task Retarget(int pr, string onto, CancellationToken ct = default);

    // The number of every PR ever opened from this branch of the repository, whatever became of it.
    Task<IReadOnlyList<int>> PrsFrom(string branch, CancellationToken ct = default);

    // Pushes the checked-out work to this branch of the remote, as the harness (never as a seat),
    // replacing the head it started from (null: the branch is new) and refused if the remote moved
    // past it: a rewritten branch goes up, work the voyage never saw is never overwritten. A refusal is the
    // remote's answer (InvalidOperationException); a push that did not reach it is the provider's failure (ProviderException).
    Task Push(string workDir, string branch, string? startedAt, CancellationToken ct = default);

    // Squash-merges the head the review read and deletes the head branch; the provider refuses when the
    // head is no longer sha. Once the merge went through, nothing after it throws.
    Task Merge(int pr, string sha, CancellationToken ct = default);

    // Whether the provider deletes a PR's head branch on merge by itself, the harness's own skip aside.
    Task<bool> DeletesMergedHeads(CancellationToken ct = default);

    // The story's newest merge onto the default branch, if it has one.
    Task<Merge?> MergeOf(int story, CancellationToken ct = default);

    // The verdict of the CI that runs outside the harness on this head.
    Task<CiState> Ci(string branch, string sha, CancellationToken ct = default);

    // What failed in that CI at this head (its newest run per workflow); null when none of them failed.
    Task<CiFailure?> Failure(string sha, CancellationToken ct = default);

    // Runs once more the failed jobs of that CI at this head, once: none when any of its red runs was run
    // again already, or never started. How many runs it sent again.
    Task<int> RerunFailed(string sha, CancellationToken ct = default);

    // What failed in the newest completed CI run per workflow on the default branch; null when none did.
    Task<CiFailure?> MainFailure(CancellationToken ct = default);

    Task<string> Head(string branch, CancellationToken ct = default);

    // Commit times on every branch of the story ahead of main: progress forgives a dead voyage.
    Task<IReadOnlyList<DateTimeOffset>> PushTimes(int story, CancellationToken ct = default);

    Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default);

    // The harness's verdicts live on the commits they judged: every status along the default branch,
    // passed, failed or pending (StatusMark.Pending: a judgment under way on some harness, which keeps
    // another from starting a second), newest commit first, as far back as depth commits.
    Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default);

    // The workflows (by file name) with a run queued or in progress.
    Task<IReadOnlySet<string>> RunningWorkflows(CancellationToken ct = default);

    // The workflow's runs started after this instant, cancelled ones not counted.
    Task<int> RunsSince(string workflow, DateTimeOffset at, CancellationToken ct = default);

    Task Dispatch(string workflow, object inputs, CancellationToken ct = default);

    // The published releases, newest first: a tag pushed by a cut that died before publishing is not one, nor is
    // a pre-release (ReleaseVersion.PreRelease).
    Task<IReadOnlyList<Release>> Releases(CancellationToken ct = default);

    // The newest published release whose tag starts with the prefix, however far back it was published:
    // Releases reads only the newest page.
    async Task<Release?> LatestRelease(string tagPrefix, CancellationToken ct = default)
    {
        return (await Releases(ct)).FirstOrDefault(r => r.Tag.StartsWith(tagPrefix, StringComparison.Ordinal));
    }

    // The published release of this very tag, a pre-release too; null with none.
    async Task<Release?> ReleaseAt(string tag, CancellationToken ct = default)
    {
        return (await Releases(ct)).FirstOrDefault(r => r.Tag == tag);
    }

    // Publishes the release of a tag the remote already holds, named as the tag, its notes written
    // by the code host: since the release it picks or, given `previous`, since that tag (a fix follows its
    // line's last version, which need not be the newest release). One already published is left as it is.
    // `latest` off: the code host is told not to show it as the repository's latest release. A pre-release's tag
    // (ReleaseVersion.PreRelease) is published as one.
    Task CreateRelease(string tag, CancellationToken ct = default, string? previous = null, bool latest = true);

    // Publishes the release of a tag the remote already holds with every file attached, by file name,
    // or leaves no published page: a failure partway publishes nothing. One already published takes
    // the files it lacks. `latest` as for CreateRelease.
    Task PublishRelease(string tag, IReadOnlyList<string> files, CancellationToken ct = default, bool latest = true);

    // One file written as a new branch cut at the default branch's head, or at the commit `from` names, as the
    // harness: the commit's sha back. A branch of that name already there is refused, never moved.
    Task<string> Commit(string branch, string path, string content, string message, CancellationToken ct = default, string? from = null);

    // The merged PRs that name a story and whose base branch starts with the prefix, each with its story.
    Task<IReadOnlyList<(int Story, PrRef Pr)>> MergedInto(string prefix, CancellationToken ct = default);

    // The branches whose name starts with the prefix.
    Task<IReadOnlyList<string>> Branches(string prefix, CancellationToken ct = default);

    // The newest tag whose name starts with the prefix, by its commit's date, a pre-release's aside; null with none.
    Task<string?> NewestTag(string prefix, CancellationToken ct = default);

    // Whether the history of the reference (a tag, a branch, a commit) holds the commit.
    Task<bool> Holds(string reference, string sha, CancellationToken ct = default);

    // The same, null where the repository has no such reference or no such commit, which Holds answers as false.
    async Task<bool?> Reaches(string reference, string sha, CancellationToken ct = default)
    {
        return await Holds(reference, sha, ct);
    }

    // The default branch's commits that change the file since this instant, oldest first.
    Task<IReadOnlyList<Merge>> Changes(string path, DateTimeOffset since, CancellationToken ct = default);

    // The file's text at the reference; null when the reference has no such file.
    Task<string?> FileAt(string path, string reference, CancellationToken ct = default);

    Task<string?> Variable(string name, CancellationToken ct = default);
}
