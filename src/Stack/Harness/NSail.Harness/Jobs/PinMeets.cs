// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text;
using System.Text.RegularExpressions;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// A pin's PR (PinOptions.Branch) the default branch moved under, before its gate (GateJob.Run). Every pin
// PR changes one line, so a PR that lands the pin together with its adaptation leaves an open pin in
// conflict with the default branch, or behind it; what a story's PR merged into the pin's branch must not
// go with it. The default branch is merged into the pin's branch in the job's slot and pushed there, never
// forced, under the pin's lock (HarnessLoop.CutOf), and the next pass gates the new head: the pin's file is
// the default branch's with the pin at the PR's version, or with the default branch's own pin where that
// one is at or past it, and the PR then lands the merged work alone. That holds where the conflict is the
// pin's line and no other: the branch changed nothing else in the file. Any other conflict closes a PR that
// holds its pin commit alone, as the default branch catching up with it does; one that holds merged work
// stays open, and the conflict goes to the story built on its branch (PinBumps.Clash).
public sealed class PinMeets(JobContext ctx, IRepository repo)
{
    Workspace Slots => ctx.WorkspaceOf(repo);

    // The job's outcome; null for a PR the gate judges as it is, which holds merged work and merges. One
    // the code host reads as conflicting and that merges here is read again on the next pass: its job
    // was planned to meet the default branch, not to run the pin's gate.
    public async Task<JobOutcome?> Meet(PullRequest pr, (PinOptions Pin, string Repository, string Version) bump, string? at, int slot, ILogger log, CancellationToken ct)
    {
        var pins = new PinBumps(ctx);
        var main = repo.DefaultBranch;
        var file = bump.Pin.File;
        var dir = await Slots.Prepare(slot, pr.HeadSha);
        var (tip, own, beyond) = await Changes(dir, bump.Pin, ct);
        var work = pr.Commits > 1 && beyond;
        if (at is not null && !work)
        {
            return await pins.Close(pr, HarnessTexts.Fill(ctx.Texts.BumpBehind, ("file", file), ("at", at), ("version", bump.Version)), $"{main} pins {at} already", ct);
        }

        string[] identity = ["-c", $"user.name={ctx.Options.CommitName}", "-c", $"user.email={ctx.Options.CommitEmail}"];
        var merge = await Shell.Run("git", [.. identity, "merge", "--no-ff", "--no-commit", tip], dir, ct: ct);
        if (merge.ExitCode == 0)
        {
            await Shell.Run("git", ["merge", "--abort"], dir);
            return pr.Conflicting ? new JobOutcome($"pin PR #{pr.Number} merges with {main} at {tip[..8]}, where the code host read a conflict — read again", Idle: true) : null;
        }
        var unmerged = Lines(await Shell.GitOut(ct, dir, "-c", "core.quotePath=false", "diff", "--name-only", "--diff-filter=U"));
        if (!own || unmerged is not [var one] || one != file || !await Take(dir, bump, at is null))
        {
            await Shell.Run("git", ["merge", "--abort"], dir);
            if (work) return await pins.Clash(pr, bump, unmerged, [.. ctx.Markers.Bodies(await repo.Thread(pr.Number, ct), await repo.Login(ct))], ct);
            return await pins.Close(pr, HarnessTexts.Fill(ctx.Texts.BumpConflict, ("repo", bump.Repository.Split('/')[^1])), $"does not merge with {main}", ct);
        }

        await Shell.Git(ct, dir, [.. identity, "commit", "-q", "-m", $"Merge {main} into {pr.HeadRef}"]);
        var head = await Shell.GitOut(ct, dir, "rev-parse", "HEAD");
        var pushed = await Shell.Run("git", [.. Slots.Guard, "push", "-q", Slots.Url, $"HEAD:refs/heads/{pr.HeadRef}"], dir,
            new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0" }, TimeSpan.FromMinutes(10), ct: ct);
        if (pushed.Failure(keep: l => !l.StartsWith("hint:", StringComparison.Ordinal)) is { } why)
        {
            log.LogWarning("pin PR #{Pr}: {Main} merged into {Branch} and not pushed: {Why}", pr.Number, main, pr.HeadRef, why);
            return new JobOutcome($"pin PR #{pr.Number}: {main} not brought into {pr.HeadRef} — its push was refused: {why}", Failed: true);
        }
        var said = at is null
            ? HarnessTexts.Fill(ctx.Texts.PinMeets, ("main", main), ("sha", head[..8]), ("file", file), ("version", bump.Version))
            : HarnessTexts.Fill(ctx.Texts.PinMeetsBehind, ("main", main), ("sha", head[..8]), ("file", file), ("at", at));
        await repo.Comment(pr.Number, $"{said}\n\n{ctx.Texts.Signature}");
        return new JobOutcome($"pin PR #{pr.Number}: {main} brought into {pr.HeadRef} at {head[..8]} — gated at its new head");
    }

    // Whether the PR's branch holds merged work: more than its pin commit, and a change since it left the
    // default branch that is not the pin's line.
    public async Task<bool> Worked(PullRequest pr, (PinOptions Pin, string Repository, string Version) bump, int slot, CancellationToken ct)
    {
        return pr.Commits > 1 && (await Changes(await Slots.Prepare(slot, pr.HeadSha), bump.Pin, ct)).Beyond;
    }

    // The checkout's head against the default branch's tip: whether it changed nothing in the pin's file but
    // the pin, and whether it changed anything beyond that line.
    async Task<(string Tip, bool Own, bool Beyond)> Changes(string dir, PinOptions pin, CancellationToken ct)
    {
        var tip = await Shell.GitOut(ct, dir, "rev-parse", Slots.Tip);
        var fork = await Shell.GitOut(ct, dir, "merge-base", "HEAD", tip);
        var changed = Lines(await Shell.GitOut(ct, dir, "-c", "core.quotePath=false", "diff", "--name-only", fork, "HEAD"));
        var own = !changed.Contains(pin.File) || OnlyPin(await Show(dir, $"{fork}:{pin.File}"), await Show(dir, $"HEAD:{pin.File}"), pin);
        return (tip, own, !own || changed.Any(f => f != pin.File));
    }

    // The pin's file as the default branch has it, staged as the merge's: with the pin at the PR's version,
    // or as it stands. False where the default branch has no such file, or no pin in it.
    static async Task<bool> Take(string dir, (PinOptions Pin, string Repository, string Version) bump, bool moved)
    {
        var file = bump.Pin.File;
        if ((await Shell.Run("git", ["checkout", "--theirs", "--", file], dir)).ExitCode != 0) return false;
        if (moved)
        {
            var path = Path.Combine(dir, file);
            var bytes = await File.ReadAllBytesAsync(path);
            var marked = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
            var text = Encoding.UTF8.GetString(bytes, marked ? Encoding.UTF8.Preamble.Length : 0, bytes.Length - (marked ? Encoding.UTF8.Preamble.Length : 0));
            if (Regex.Match(text, bump.Pin.Pattern) is not { Success: true } m) return false;
            var pinned = text[..m.Groups[1].Index] + bump.Version + text[(m.Groups[1].Index + m.Groups[1].Length)..];
            await File.WriteAllTextAsync(path, pinned, new UTF8Encoding(marked));
        }
        return (await Shell.Run("git", ["add", "--", file], dir)).ExitCode == 0;
    }

    // Whether two versions of the pin's file differ in the pin alone.
    internal static bool OnlyPin(string? before, string? after, PinOptions pin)
    {
        return Blank(before, pin) is { } a && Blank(after, pin) is { } b && a == b;
    }

    static string? Blank(string? text, PinOptions pin)
    {
        if (text is null || Regex.Match(text, pin.Pattern) is not { Success: true } m) return null;
        return text[..m.Groups[1].Index] + text[(m.Groups[1].Index + m.Groups[1].Length)..];
    }

    static async Task<string?> Show(string dir, string what)
    {
        var shown = await Shell.Run("git", ["show", what], dir, stdoutOnly: true);
        return shown.ExitCode == 0 ? shown.Output : null;
    }

    static List<string> Lines(string output)
    {
        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
    }
}
