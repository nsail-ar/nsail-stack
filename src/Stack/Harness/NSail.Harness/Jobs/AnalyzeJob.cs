// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using NSail.Harness.Agents;
using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// The analyst shapes one story in Analyze into what a cold builder needs, or reads why a `stalled` one died.
// Four ways out: no question fired a trigger -> Ready; one did -> stays in Analyze wearing `ruling` with only
// that question on the thread (never a release red's: its ruling is refused and counted as a death, since the
// release waits for no hand); a Ready story whose change must touch a path the screen holds (its
// protected.txt) -> Ready wearing `ruling` and `screened` until a hand adds `allow-protected`; the story is
// already built (its PR merged, or another story's merge did its work and its fix.txt names those commits,
// and main meets every criterion) -> Merged, so no empty voyage is sent; the story is several that must land
// apart (a change in one repository and its use in another) -> its parts are filed under it and it is built
// through them (never a release red or a stalled story: those are one fix); the story needs work in another
// repository first -> those parts are filed beside it and it waits `blocked` on them (Elsewhere, never while a
// part it filed before has not landed; a product's red takes this way out alone when its fix is another
// repository's); a stalled story is unstuck by verbs the harness runs (Verbs), each once per
// cause, or waits blocked on the story the harness files about itself when a cause takes one twice; what
// only a hand can do -> held `stalled` where it stands, the hand's act the comment's first line, and no
// analysis takes it until a hand lifts `stalled` (Held, open to a release red); so is a stall round's ready
// when nothing moved since the stall read before it. A
// death with no verdict is sent again on the next pass; the second in a row
// (or the first of a story that was already stalled) stamps `stalled` and `ruling`, and it is not taken
// again. One the agent's API ended is no death: the provider's, said on the story and sent again after the
// backoff. A `telemetry` story whose error did not recur is closed as completed (Closed); the watch files it
// again if the error comes back.
public sealed partial class AnalyzeJob(WorkItem item, JobContext ctx, JobHistory history) : IJob
{
    const string Out = ".analysis";

    JobStep Step => ctx.StepOf(Item);

    AgentOptions Seat => Step.Agent!;

    // The repositories a story's label routes to (RepositoryOptions.Label): where its parts in another
    // repository are built (the Elsewhere verdict).
    IReadOnlyList<RepositoryOptions> Elsewhere => ctx.Options.Repositories.Where(r => r.Label is not null).ToList();

    public WorkItem Item { get; } = item;

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var n = Item.Story!.Value;
        var board = ctx.Board;
        var log = ctx.Logs.CreateLogger($"analyze#{n}");

        var (title, body, open) = await board.Story(n, ct);
        var labels = await board.Labels(n, ct);
        var stage = await board.StageOf(n, ct);
        _release = IsRelease(labels);
        var why = stage != Stages.Analyze ? $"its stage is {stage}, not Analyze"
            : !open ? "it is closed"
            : labels.Overlaps([.. Labels.NotAnalyzed, .. Labels.Locks]) ? "it carries a hold or a lock"
            : labels.Contains(Labels.Stalled) && await board.HeldForHand(n, ctx.Markers, await ctx.Repo.Login(ct), ct) ? $"it is held for a hand, until one lifts `{Labels.Stalled}`"
            : !_release && await board.Children(n, ct) > 0 ? "it has sub-issues: a spine is built through its children"
            : null;
        if (why is not null) return new JobOutcome($"not analyzed — {why}", Idle: true);

        var stalled = labels.Contains(Labels.Stalled) && !await RoutedElsewhere(n, ct);
        await board.AddLabels(n, Labels.Analyzing);
        try
        {
            var started = DateTimeOffset.UtcNow;
            var dir = await ctx.Workspace.Prepare(slot);
            // An analysis's out folder is its own: what an earlier story left there (a stalled mark, a
            // verdict) would be read as this one's.
            var outDir = Path.Combine(dir, Out);
            await ctx.Remove(outDir, ct);
            Directory.CreateDirectory(outDir);
            await File.WriteAllTextAsync(Path.Combine(outDir, "original.md"), $"{StoryDossier.Heading(ctx.Names.Ref(n), title, labels, body)}\n\n{StoryDossier.Filed(body, labels)}", ct);
            var dossier = new StoryDossier(ctx, history);
            var counts = await new StoryCounts(ctx, history).ForAnalyst(Item, n, title, stalled, ct);
            await File.WriteAllTextAsync(Path.Combine(outDir, "thread.md"), $"{counts}\n\n{StoryDossier.Thread(await board.Comments(n, ct), await dossier.Trusted(ct), dossier.Reading())}", ct);
            await File.WriteAllTextAsync(Path.Combine(outDir, "labels-known.txt"), string.Join(' ', await KnownLabels(ct)), ct);
            if (await Family(board, ctx.Names, n, ct) is { } family) await File.WriteAllTextAsync(Path.Combine(outDir, "family.md"), family, ct);
            if (Elsewhere.Count > 0) await File.WriteAllLinesAsync(Path.Combine(outDir, "repositories.txt"), Elsewhere.Select(r => $"{r.Label} {r.Name}"), ct);
            if (_release) await File.WriteAllTextAsync(Path.Combine(outDir, "release.md"), await ReleaseDossier(n, dir, ct), ct);
            if (stalled) await File.WriteAllTextAsync(Path.Combine(outDir, "stalled.txt"), "stalled", ct);
            // What woke the analyst, which its verbs are counted by.
            if (stalled) await File.WriteAllTextAsync(Path.Combine(outDir, "cause.txt"), await CauseOf(n, ct), ct);
            await dossier.WritePrs(n, outDir, ct);
            if (stalled) await dossier.WriteRuns(n, outDir, ct);

            var env = await ctx.LaneEnv(started.AddMinutes(Step.Minutes), Item, Step, ct);
            await using (var w = new StreamWriter(logPath, append: true) { AutoFlush = true })
            {
                await w.WriteLineAsync(LogHeading(ctx.Names.Ref(n), title, stalled, ctx.Options.Machine, slot, labels, body));
                await ctx.Prepare(dir, env, w, ct);
            }

            var prompt = await SeatPrompt.Read(dir, Seat, new Dictionary<string, string>
            {
                ["ISSUE"] = n.ToString(CultureInfo.InvariantCulture),
                ["REPO"] = ctx.Repo.Name,
                ["OUT"] = Out,
                ["PROTECTED"] = string.Join(", ", ctx.Options.ProtectedPaths.Select(p => $"`{p}`")),
            }, ct);
            // The seat reads the board from disk and writes its verdict to disk: it holds no token to the board.
            // What a hand reads to unstick the line it asks through the read door, with its job's token alone.
            var door = ctx.Doors.Open(n, logPath);
            AgentResult result;
            try
            {
                var mcp = Path.Combine(outDir, "mcp.json");
                await File.WriteAllTextAsync(mcp, ReadMcp(ctx.Options.Bash, Path.Combine(AppContext.BaseDirectory, "shims", "harness-read"), ctx.Options.PublicUrl, door.Token), ct);
                result = await ctx.RunSeat(new AgentRun(
                    prompt, dir, Seat.Model,
                    Access: AgentAccess.Reader,
                    MaxTurns: 300,
                    Timeout: TimeSpan.FromMinutes(Step.Minutes),
                    Env: ctx.SeatEnv(env),
                    LogPath: logPath,
                    Marketplace: dir,
                    Mcp: mcp,
                    Tools: [$"mcp__{ReadServer}__*"]), ct, n);
            }
            finally
            {
                ctx.Doors.Close(door);
            }

            var ending = await Act(n, title, dir, outDir, logPath, stalled, result, log, ct);
            // The wall is the outcome of a run that left no verdict alone: a verdict applied, refused or counted ends the job as itself, with its event.
            return ending.Outcome(result.QuotaRefused && ending is { Event: null, Failed: false } ? result.QuotaUntil ?? DateTimeOffset.UtcNow.AddHours(1) : null);
        }
        finally
        {
            await board.RemoveLabel(n, Labels.Analyzing);
        }
    }

    // The story's family as the seat reads it (`family.md`): the story it hangs under, those that hang under
    // the same one and those that hang under it, each with the stage it stands in; null with no parent and no
    // sub-issue. A title is the board's text, whoever wrote it: laid fenced, a line each under its reference.
    internal static async Task<string?> Family(IBoard board, StoryNames names, int n, CancellationToken ct)
    {
        var parent = await board.Parent(n, ct);
        var subs = await board.SubIssues(n, ct);
        if (parent is null && subs.Count == 0) return null;
        IReadOnlyList<FamilyStory> beside = parent is null ? [] : [.. (await board.SubIssues(parent.Number, ct)).Where(s => s.Number != n)];
        var titles = new List<string>();
        async Task<string> Line(FamilyStory story, string state)
        {
            var stage = await board.StageOf(story.Number, ct);
            titles.Add($"{names.Ref(story.Number)} — {story.Title.ReplaceLineEndings(" ")}");
            return $"{names.Ref(story.Number)} ({(Stages.None(stage) ? "no stage" : stage)}{state})";
        }
        var lines = new List<string>();
        if (parent is not null) lines.Add($"Parent: {await Line(parent, "")}");
        if (beside.Count > 0) lines.Add("Under the same parent:");
        foreach (var other in beside) lines.Add($"- {await Line(other, other.Open ? ", open" : ", closed")}");
        if (subs.Count > 0) lines.Add("Sub-issues:");
        foreach (var sub in subs) lines.Add($"- {await Line(sub, sub.Open ? ", open" : ", closed")}");
        return $"{string.Join('\n', lines)}\n\nTitles:\n{Untrusted.Fence(string.Join('\n', titles))}\n";
    }

    // The read door's MCP server, as the seat's run names it.
    internal const string ReadServer = "harness";

    // The read door's server in the CLI's file: the shim, told where the door is and the job's token.
    internal static string ReadMcp(string bash, string shim, string url, string token)
    {
        var server = new { command = bash, args = new[] { shim }, env = new Dictionary<string, string> { ["HARNESS_URL"] = url, ["HARNESS_READ_TOKEN"] = token } };
        return System.Text.Json.JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object> { [ReadServer] = server } });
    }

    // The job log's first line; a Watch story's title is log text, so it follows fenced, as in original.md.
    internal static string LogHeading(string reference, string title, bool stalled, string machine, int slot, IEnumerable<string> labels, string body)
    {
        var tail = $"{(stalled ? " (stalled)" : "")} on {machine} slot {slot}";
        return StoryDossier.IsWatch(labels, body) ? $"== analyze {reference}{tail}\n{Untrusted.Fence(title)}" : $"== analyze {reference} {title}{tail}";
    }

    // A ready's labels.txt is the story's whole routing: a routing label the story wears and it does not carry comes
    // off, or RepositorySet.RoutedBy keeps sending every voyage to that repository. A labels.txt with nothing the
    // board knows says nothing, and removes nothing.
    internal static IReadOnlyList<string> StaleRouting(IReadOnlyCollection<string> written, IEnumerable<string> worn, IEnumerable<string> routing)
    {
        if (written.Count == 0) return [];
        var routes = routing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return worn.Where(l => routes.Contains(l) && !written.Contains(l, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    async Task<Ending> Act(int n, string title, string dir, string outDir, string logPath, bool stalled, AgentResult result, ILogger log, CancellationToken ct)
    {
        var board = ctx.Board;
        string Read(string f)
        {
            var path = Path.Combine(outDir, f);
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        var verdict = Read("verdict.txt").Split('\n').FirstOrDefault()?.Trim() ?? "";
        var comment = Markers.StripStory(Read("comment.md"));
        var ruled = Markers.StripStory(Read("ruled.md"));
        var body = Markers.StripStory(Read("body.md"));

        // What the harness said of a verdict it refuses, which counts as an analysis with none.
        string? refusal = null;
        // Whether the seat's words are on the story: its verdict was taken, whatever its acts came to.
        var said = false;

        // The blockers the seat filed (`waits.txt`; null: it left no file), and what is wrong with them or with a file that is
        // missing where these words name one.
        var filedWaits = File.Exists(Path.Combine(outDir, "waits.txt")) ? Read("waits.txt") : null;
        var (waits, unreadWaits) = Numbered(filedWaits ?? "", ctx.Names.Key);
        async Task<string?> WrongWaits(string words)
        {
            if (WrittenBlockers.Unfiled(words, filedWaits, ctx.Names.Key).Where(b => b != n).ToList() is { Count: > 0 } unfiled) return HarnessTexts.Fill(ctx.Texts.WaitsUnfiled, ("blockers", Refs(unfiled)));
            return await Rings(n, waits, ct) is { Count: > 0 } rings ? HarnessTexts.Fill(ctx.Texts.WaitsRing, ("rings", string.Join("; ", rings.Values.Select(ReleaseIssues.Said)))) : null;
        }

        // The comment, with the lift each of these events makes (JobContext.Lifting).
        async Task Post(params string[] events)
        {
            var posted = comment;
            if (ruled.Trim().Length > 0)
            {
                posted = $"{ruled}\n\n{comment}";
                if (Seat.RuledLabel is { } ruledLabel) await board.AddLabels(n, ruledLabel);
            }
            await board.Comment(n, await ctx.Lifting(Item, n, JobContext.Stamped(posted, Seat), ct, events));
            said = true;
        }

        switch (verdict)
        {
            case "VERDICT: acted" when stalled && comment.Trim().Length > 0 && Verb.Read(Read("verdict.txt")) is { Verbs.Count: > 0 } acted:
                foreach (var line in acted.Unknown) log.LogWarning("#{Story}: `{Line}` is no verb the harness runs — left out", n, line);
                await Post();
                if (await RunVerbs(n, acted.Verbs, log, ct) is { } ran) return ran;
                // Counted as a death below: nothing the analyst asked could be run, so the stall is a hand's.
                break;
            case "VERDICT: ready" or "VERDICT: ruling" when _release && comment.Trim().Length > 0:
                comment = await ReleaseOutputs(n, comment, outDir, logPath, ct);
                await Post(verdict == "VERDICT: ready" ? "Ready" : "Ruling");
                return verdict == "VERDICT: ready" ? new Ending("Ready", "Ready") : new Ending("ruling", "Ruling");
            case not "VERDICT: hand" when _release && verdict.StartsWith("VERDICT:", StringComparison.Ordinal):
                refusal = ctx.Texts.ReleaseVerdict;
                break;
            case "VERDICT: ready" when body.Trim().Length > 0 && comment.Trim().Length > 0:
                var allowed = SeatOutput.AllowedLabels(Read("labels.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), await KnownLabels(ct));
                if (ReleaseJob.IsSuiteRed(ctx.Options, title) && Elsewhere.FirstOrDefault(r => r.Name != ReleaseJob.HomeOf(ctx.Options, title) && allowed.Contains(r.Label!, StringComparer.OrdinalIgnoreCase)) is { } away)
                {
                    refusal = HarnessTexts.Fill(ctx.Texts.RedRouted, ("repo", away.Name));
                    break;
                }
                var (still, read) = stalled ? await Weighed(n, ct) : (null, null);
                if (still is { } before)
                {
                    await Post();
                    return await HoldForHand(n, $"{HarnessTexts.Fill(ctx.Texts.StallStill, ("stalled", $"{before:yyyy-MM-dd HH:mm}"))} {ctx.Texts.Signature}", ct);
                }
                if (await WrongWaits($"{body}\n{comment}") is { } wrong)
                {
                    refusal = wrong;
                    break;
                }
                if (NotTaken(ctx.Texts.WaitsRefused, unreadWaits) is { } untaken) comment = $"{comment.TrimEnd()}\n\n{untaken}";
                var written = File.Exists(Path.Combine(outDir, "tests.txt")) ? Read("tests.txt") : null;
                if (ListedTests(written, written is null || await BuiltHere(n, allowed, ct) ? dir : null) is { } listed) comment = $"{comment.TrimEnd()}{(listed.Refused is null ? "" : $"\n\n{listed.Refused}")}\n\n{StoryTests.Marker(listed.Accepted)}";
                if (read is not null) comment = $"{comment.TrimEnd()}\n\n{read}";
                var (triage, unsorted) = await Triaged(n, title, dir, Read("triage.txt"), ct);
                if (unsorted is not null)
                {
                    refusal = HarnessTexts.Fill(ctx.Texts.TriageRefused, ("why", unsorted));
                    break;
                }
                if (triage is not null) comment = $"{comment.TrimEnd()}\n\n{RedTriage.Marker(triage)}";
                comment = await FoundAt(n, title, comment, ct);
                await ctx.Board.UpdateBody(n, body, ct);
                foreach (var label in allowed)
                {
                    try
                    {
                        await board.AddLabels(n, label);
                    }
                    catch (ProviderException)
                    {
                    }
                }
                foreach (var stale in StaleRouting(allowed, await board.Labels(n, ct), Elsewhere.Select(r => r.Label!))) await board.RemoveLabel(n, stale);
                await Post(triage?.Kind switch { RedTriage.None => ["Halve"], RedTriage.Complex => ["Reverted", "Ready"], _ => ["Ready"] });
                await WrittenBlockers.Link(board, n, waits, ct, ctx.Repos);
                if (await Root(n, outDir, logPath, ct) is { } unfiled) return unfiled;
                if (triage is { Kind: RedTriage.Complex } && await Revert(n, title, dir, triage, ct) is { } reverted) return reverted;
                await Hold(n, Read("protected.txt"), ct);
                // A culprit nobody named is the release job's to find, halving the commits (ReleaseJob.Halved).
                if (triage is { Kind: RedTriage.None }) return new Ending("Ready — no culprit named: the cut's commits are halved", "Halve");
                // The move is the Ready event's (WorkerTypes), once the lock is off.
                return new Ending("Ready", "Ready");
            // A verdict that ends the story, or hides it under its parts, would leave its merge into a line owed to no one.
            case "VERDICT: split" or "VERDICT: closed" or "VERDICT: done" when comment.Trim().Length > 0 && await OwesMain(n, verdict["VERDICT: ".Length..], ct) is { } owes:
                refusal = owes;
                break;
            case "VERDICT: split" when !stalled && !ctx.Texts.IsRed(title) && comment.Trim().Length > 0 && StoryParts.Read(outDir) is { } parts:
                if (UnfiledIn(parts) is { } inParts)
                {
                    refusal = inParts;
                    break;
                }
                return await Split(n, parts, dir, Post, ct);
            case "VERDICT: elsewhere" when await PartsAway(n, ct) is { Count: > 0 } pending:
                // A second batch of parts would file the first one twice.
                refusal = HarnessTexts.Fill(ctx.Texts.ElsewhereTwice, ("parts", Refs(pending)));
                break;
            case "VERDICT: elsewhere" when (!ctx.Texts.IsRed(title) || ReleaseJob.IsSuiteRed(ctx.Options, title)) && body.Trim().Length > 0 && comment.Trim().Length > 0
                && StoryParts.Read(outDir, fewest: 1) is { } elsewhere && elsewhere.All(p => RepositoryOf(p) is not null):
                if ((UnfiledIn(elsewhere) ?? await WrongWaits(DeclaresParts().Replace(body, ""))) is { } wrongAway)
                {
                    refusal = wrongAway;
                    break;
                }
                comment = await FoundAt(n, title, comment, ct);
                return await SendElsewhere(n, title, body, Read("labels.txt"), elsewhere, waits, Post, ct);
            case "VERDICT: ruling" when ctx.Texts.IsRed(title):
                refusal = ctx.Texts.RedRulingRefused;
                break;
            case "VERDICT: ruling" when comment.Trim().Length > 0:
                await Post("Ruling");
                // One that waits for this story is what the ruling settles: it is linked by the analysis that reads the answer.
                var ringed = await Rings(n, waits, ct);
                await WrittenBlockers.Link(board, n, [.. waits.Where(b => !ringed.ContainsKey(b))], ct, ctx.Repos);
                return new Ending("ruling", "Ruling");
            case "VERDICT: hand" when comment.Trim().Length > 0:
                return await HoldForHand(n, JobContext.Stamped(comment, Seat), ct);
            case "VERDICT: unwalkable" when comment.Trim().Length > 0 && !ctx.Texts.IsRed(title):
                await Post("Unwalkable");
                return new Ending("unwalkable", "Unwalkable");
            case "VERDICT: closed" when !(await board.Labels(n, ct)).Contains(Labels.Telemetry):
                // Only the watch's stories are refiled when the error recurs.
                refusal = ctx.Texts.ClosedNotTelemetry;
                break;
            case "VERDICT: closed" when comment.Trim().Length > 0:
                await Post("Closed");
                return new Ending("closed as completed", "Closed");
            case "VERDICT: done" when comment.Trim().Length > 0:
                var (fix, refused) = await NamedFix(n, title, dir, Read("fix.txt"), ct);
                if (refused is not null)
                {
                    refusal = refused;
                    break;
                }
                if (await OffItsLine(n, fix, ct) is { } offLine)
                {
                    refusal = offLine;
                    break;
                }
                if (fix.Count > 0) comment = $"{comment.TrimEnd()}\n\n{Markers.Fix(fix)}";
                await Post("Done");
                return new Ending("done", "Done");
        }

        // A verdict the harness refused or took is the seat's, whatever ended its run after it.
        if (refusal is null && !said && result.QuotaRefused) return "quota — no verdict, sent again after the wall";

        // The agent's API ended the analysis, not the story: said with no death marker, so it neither
        // counts toward `stalled` and `ruling` nor stalls a story already stalled, and the loop ends the
        // job on the provider, to be sent again after the backoff. The second seat in a row that left no result is
        // a death, said as one below.
        var (silent, twice) = ("", "");
        if (refusal is null && result.ApiFailure is { } failure)
        {
            var kind = failure.Exit is null ? Markers.FailedApi : Markers.SilentSeat;
            if (await ctx.ProviderEnded(n, kind, HarnessTexts.Fill(ctx.Texts.AnalysisProviderEnded, ("machine", ctx.Options.Machine), ("why", failure.Said)), ct)) throw new AgentApiException(failure, result.Result);
            (silent, twice) = ($"\n{Markers.ProviderEnded(kind)}", $"{ctx.Texts.SeatSilentTwice} ");
        }
        else if (result.TurnsSpent)
        {
            twice = $"{ctx.Texts.TurnsSpentFirst} ";
        }

        // The second death in a row since a hand last lifted a hold is not sent a third time;
        // a story already stalled had its first death before this one. A refused verdict is one, said with why.
        // Each death is said on the story with its marker, so any harness counts the same run.
        var since = await ctx.LastLift(n, ct);
        var late = refusal is null && result.TimedOut;
        var deaths = ctx.Markers.InARow(await board.Comments(n, ct), Markers.AnalysisDied, await ctx.Repo.Login(ct), since) + 1;
        if (stalled || deaths >= 2)
        {
            await board.AddLabels(n, Labels.Stalled, Labels.Ruling);
            await board.Comment(n, JobContext.Signed(twice + HarnessTexts.Fill(refusal is null ? ctx.Texts.AnalysisDiedTwice : $"{refusal} {ctx.Texts.AnalysisRefusedTwice}", ("machine", ctx.Options.Machine)), Seat) + $"\n{Markers.AnalysisDied}{silent}");
            return new Ending("died twice — stalled and ruling", Failed: true, OutOfTime: late);
        }
        await board.Comment(n, $"{twice}{HarnessTexts.Fill(refusal is null ? ctx.Texts.AnalysisDied : $"{refusal} {ctx.Texts.AnalysisRefused}", ("machine", ctx.Options.Machine))} {ctx.Texts.Signature}\n{Markers.AnalysisDied}{silent}");
        return new Ending("no verdict — sent again on the next pass", Failed: true, OutOfTime: late);
    }

    // The cause of the stall: the newest wake said since anyone last lifted a hold, else the stall itself: a stall
    // the harness ended has no say in the next one's.
    async Task<string> CauseOf(int n, CancellationToken ct)
    {
        var since = await ctx.Board.LastLiftByAnyone(n, ct);
        return ctx.Markers.WakeOf(await ctx.Board.Comments(n, ct), await ctx.Repo.Login(ct), since) ?? Verb.Stalled;
    }

    // Each verb run once per cause: a verdict asking for one the cause already took within the window
    // runs none of its verbs and files a story about the harness instead (once, however often it is asked
    // again), and this story waits blocked on it. A verb run or filed is said with its marker, so any
    // harness counts the same; a refused one with none. Null when nothing could be run.
    async Task<Ending?> RunVerbs(int n, IReadOnlyList<Verb> verbs, ILogger log, CancellationToken ct)
    {
        var board = ctx.Board;
        var cause = await CauseOf(n, ct);
        var past = ctx.Markers.VerbsOf(await board.Comments(n, ct), await ctx.Repo.Login(ct));
        var now = DateTimeOffset.UtcNow;
        var repeated = false;
        foreach (var verb in verbs)
        {
            var earlier = past.Where(p => p.Verb == verb.Key && p.Cause == cause && now - p.At < Verb.Window).ToList();
            if (earlier.Where(p => p.Kind == "verb").Select(p => (DateTimeOffset?)p.At).Min() is not { } first) continue;
            repeated = true;
            if (earlier.Any(p => p.Kind == "verb-filed"))
            {
                log.LogWarning("#{Story}: `{Verb}` ({Cause}) taken again — its story is filed already", n, verb, cause);
                continue;
            }
            var title = HarnessTexts.Fill(ctx.Texts.VerbRepeatTitle, ("verb", verb), ("cause", cause));
            var body = HarnessTexts.Fill(ctx.Texts.VerbRepeatBody, ("story", ctx.Names.Ref(n)), ("verb", verb), ("cause", cause), ("first", $"{first:yyyy-MM-dd HH:mm}"), ("second", $"{now:yyyy-MM-dd HH:mm}"));
            var story = await board.CreateStory(title, body, ctx.Options.HarnessLabels, ct);
            await board.SetStage(story, Stages.Analyze, ct);
            await board.Comment(n, await ctx.Lifting(Item, n, $"{HarnessTexts.Fill(ctx.Texts.VerbRepeated, ("verb", verb), ("cause", cause), ("first", $"{first:yyyy-MM-dd HH:mm}"), ("story", ctx.Names.Ref(story)))} {ctx.Texts.Signature}\n{Markers.VerbFiled(verb.Key, cause)}", ct, "Repeated"));
            await WrittenBlockers.Link(board, n, [story], ct, ctx.Repos);
        }
        if (repeated) return new Ending($"a verb taken twice for {cause} — filed, waits on it", "Repeated");
        var ran = new List<string>();
        foreach (var verb in verbs)
        {
            var (done, refused) = await Run(n, verb, ct);
            if (refused is not null)
            {
                await board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.VerbRefused, ("verb", verb), ("why", refused))} {ctx.Texts.Signature}");
                log.LogWarning("#{Story}: `{Verb}` not run — {Why}", n, verb, refused);
                continue;
            }
            await board.Comment(n, await ctx.Lifting(Item, n, $"{HarnessTexts.Fill(ctx.Texts.VerbRan, ("verb", verb), ("cause", cause), ("what", done))} {ctx.Texts.Signature}\n{Markers.Verb(verb.Key, cause)}", ct, "Acted"));
            ran.Add(verb.ToString());
        }
        return ran.Count > 0 ? new Ending($"acted ({cause}): {string.Join(", ", ran)}", "Acted") : null;
    }

    // What one verb did, or why it was not run. The PR a verb acts on is the story's open one in any
    // repository the harness gates (RepositorySet.Gates): a regate, the one red at its head.
    async Task<(string? Done, string? Refused)> Run(int n, Verb verb, CancellationToken ct)
    {
        var gated = verb.Name is Verb.Regate || verb.Name is Verb.Rerun && verb.Argument is "gate" or "review"
            ? (await ctx.Repos.PrsOf(n, "open", ct)).Where(p => ctx.Repos.Gates(p.Repo)).ToList()
            : [];
        switch (verb.Name)
        {
            case Verb.Regate:
                if (gated.Count == 0) return (null, "the story has no PR open");
                foreach (var open in gated)
                {
                    var repo = ctx.Repos.Of(open.Repo);
                    var head = (await repo.Pr(open.Number, ct)).HeadSha;
                    var bodies = ctx.Markers.Bodies(await repo.Thread(open.Number, ct), await repo.Login(ct)).ToList();
                    if (head.Length == 0 || Markers.VerdictAt(bodies, head) != CiState.Red) continue;
                    var at = head[..Math.Min(8, head.Length)];
                    var said = HarnessTexts.Fill(ctx.Texts.VerbRegated, ("pr", open.Number), ("head", at));
                    await repo.Comment(open.Number, $"{said} {ctx.Texts.Signature}\n{Markers.GateLapsed(head)}");
                    try
                    {
                        await repo.SetStatus(head, Markers.GateContext, "pending", "the analyst's regate: gated again", ct);
                    }
                    catch (ProviderException)
                    {
                    }
                    await ctx.Board.SetStage(n, Stages.Review, ct);
                    return (said, null);
                }
                return (null, $"{string.Join(", ", gated.Select(p => $"PR #{p.Number}"))} carries no red at its head");
            case Verb.Rerun when ctx.Verbs is { } verbs:
                var kind = Verb.Reruns[verb.Argument!];
                var pr = kind is WorkKind.Gate or WorkKind.Review ? gated.FirstOrDefault() : null;
                if (kind is WorkKind.Gate or WorkKind.Review && pr is null) return (null, "the story has no PR open");
                var item = new WorkItem(kind, n, pr?.Number, "manual", "the analyst's rerun", PrRepo: pr is null || ctx.Repos.IsDefault(pr.Repo) ? null : pr.Repo);
                var why = await verbs.Rerun(item, ct);
                return why is null ? (ctx.Texts.VerbSent, null) : (null, why);
            case Verb.Unlock when ctx.Verbs is { } verbs:
                var (refused, left) = await verbs.Unlock(verb.Argument!, ct);
                return refused is null ? ($"{HarnessTexts.Fill(ctx.Texts.VerbUnlocked, ("lock", verb.Argument))}{(left is null ? "" : $" {left}")}", null) : (null, refused);
            case Verb.Cut when ctx.Verbs is { } verbs:
                var no = await verbs.Cut(verb.Argument!, ct);
                return no is null ? (ctx.Texts.VerbSent, null) : (null, no);
            default:
                return (null, "this harness runs no job for its analyst");
        }
    }

    // The commits of the default branch a done verdict names as already holding the story's work
    // (fix.txt, one sha per line), each checked in the slot's clone and written whole. A release red
    // with no merge of its own names at least one: the release carries what is named and nothing else.
    // Why no verdict that ends the story — `done`, `closed`, `split` — ends the analysis of one fixed on a line's
    // branch: the default branch still lacks its carry (Carries), and the story would end short of it. Null where
    // nothing is owed, or the story wears `no-carry`.
    async Task<string?> OwesMain(int n, string verdict, CancellationToken ct)
    {
        if (!ctx.Repos.Lined || (await ctx.Board.Labels(n, ct)).Contains(Labels.NoCarry)) return null;
        var owed = await Carries.Owed(ctx.Repos, ctx.Board, ctx.Markers, ctx.Names, n, ct);
        if (owed.Count == 0) return null;
        return HarnessTexts.Fill(ctx.Texts.DoneOwesMain, ("verdict", verdict), ("branch", owed[^1].Base), ("default", ctx.Repos.Default.DefaultBranch), ("prs", string.Join(", ", owed.Select(pr => $"#{pr.Number}"))));
    }

    // Why `done` cannot end a story of a fix (ReleaseIssues.PatchOf): the fix is cut from its line's branch, and
    // that branch holds neither the commits the analysis named nor, with none named, a merge of the story. Done
    // so, the version would publish without it. Null for any other story, and where the line holds the work.
    async Task<string?> OffItsLine(int n, IReadOnlyList<string> fix, CancellationToken ct)
    {
        if (!ctx.Repos.Lined || await ReleaseIssues.PatchOf(ctx.Board, ctx.Repo, ctx.Options, n, ct) is not { } patch) return null;
        var mirror = await ctx.Workspace.Tags();
        var line = await ReleaseJob.LineAt(ctx.Options, patch.Product, patch.Version, mirror, ct);
        var lacks = new List<string>();
        foreach (var sha in fix)
        {
            if (line is null || (await Shell.Run("git", ["merge-base", "--is-ancestor", sha, line.Value.Sha], mirror, ct: ct)).ExitCode != 0) lacks.Add($"`{sha[..Math.Min(8, sha.Length)]}`");
        }
        if (fix.Count == 0 && (await ctx.Repos.Default.PrsOf(n, "merged", ct)).Any(pr => pr.MergeSha is not null && pr.Base == patch.Branch)) return null;
        if (fix.Count > 0 && lacks.Count == 0) return null;
        var what = fix.Count == 0 ? "any work of this story: the analysis named no commit, and no PR of the story merged into it" : $"{string.Join(", ", lacks)}, which the analysis named";
        return HarnessTexts.Fill(ctx.Texts.DoneOffItsLine, ("version", patch.Version), ("branch", patch.Branch), ("what", what), ("default", ctx.Repos.Default.DefaultBranch));
    }

    // A commit named for a story of a fix may be one its line's branch alone holds: the fix is cut from there.
    async Task<(IReadOnlyList<string> Shas, string? Refused)> NamedFix(int n, string title, string dir, string named, CancellationToken ct)
    {
        var shas = new List<string>();
        var line = ctx.Repos.Lined && await ReleaseIssues.PatchOf(ctx.Board, ctx.Repo, ctx.Options, n, ct) is { } patch
            ? (await ReleaseJob.LineAt(ctx.Options, patch.Product, patch.Version, await ctx.Workspace.Tags(), ct))?.Sha : null;
        foreach (var name in named.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct())
        {
            if (!ShaName().IsMatch(name)) return ([], HarnessTexts.Fill(ctx.Texts.DoneFixNotThere, ("sha", "a line that is no sha")));
            var whole = await Shell.Run("git", ["rev-parse", "--verify", "--quiet", $"{name}^{{commit}}"], dir);
            if (whole.ExitCode != 0 || (await Shell.Run("git", ["merge-base", "--is-ancestor", whole.Output.Trim(), $"origin/{ctx.Repo.DefaultBranch}"], dir)).ExitCode != 0
                && (line is null || (await Shell.Run("git", ["merge-base", "--is-ancestor", whole.Output.Trim(), line], dir)).ExitCode != 0))
            {
                return ([], HarnessTexts.Fill(ctx.Texts.DoneFixNotThere, ("sha", $"`{name}`")));
            }
            shas.Add(whole.Output.Trim());
        }
        if (shas.Count == 0 && ctx.Texts.IsRed(title) && (await ctx.Repos.PrsOf(n, "merged", ct)).Count == 0) return ([], ctx.Texts.DoneNamesNoFix);
        return (shas.Distinct().ToList(), null);
    }

    [GeneratedRegex("^[0-9a-f]{7,40}$")] private static partial Regex ShaName();

    // The first red is the story's body, which the analysis rewrites: the commit it was found at, its failed
    // tests and their cases go on with the analysis's comment.
    async Task<string> FoundAt(int n, string title, string comment, CancellationToken ct)
    {
        if (!ReleaseJob.IsSuiteRed(ctx.Options, title)) return comment;
        var body = (await ctx.Board.Story(n, ct)).Body;
        if (ReleaseJob.FoundAt([], body) is not { } sha) return comment;
        var cases = Markers.RedCasesOf(body);
        var tests = ReleaseJob.FailedIn(body);
        return $"{comment.TrimEnd()}\n\n{Markers.RedAt(sha)}{(tests.Count > 0 ? $"\n{Markers.RedTests(tests)}" : "")}{(cases.Count > 0 ? $"\n{Markers.RedCases(cases)}" : "")}";
    }

    // A complex red's culprits reverted on the default branch as its own PR (CulpritRevert), their stories
    // sent back to Ready. One that does not revert cleanly opens none: the release job says where it stopped.
    async Task<Ending?> Revert(int n, string title, string dir, Triage triage, CancellationToken ct)
    {
        if (!ReleaseJob.IsSuiteRed(ctx.Options, title)) return null;
        var revert = new CulpritRevert(ctx);
        var (pr, _) = await revert.Open(n, triage, dir, ct);
        if (pr is not { } opened) return null;
        await revert.SendBack(n, $"PR #{opened}", triage, dir, ct);
        var head = await Shell.GitOut(ct, dir, "rev-parse", "HEAD");
        await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.RevertOpened, ("pr", opened), ("branch", ctx.Repo.DefaultBranch))} {ctx.Texts.Signature}\n{Markers.Revert(head)}");
        return new Ending($"complex — its culprits reverted on {ctx.Repo.DefaultBranch}, PR #{opened}", "Reverted");
    }

    // A release red's sort of its failed tests (triage.txt, RedTriage), read against the story's thread
    // and the default branch, where its fix is built: each culprit is written whole and must be a commit of
    // it that moves no pin, which is never reverted. None for any other story, or when the analyst wrote none.
    async Task<(Triage? Triage, string? Refused)> Triaged(int n, string title, string dir, string written, CancellationToken ct)
    {
        if (written.Trim().Length == 0 || !ReleaseJob.IsSuiteRed(ctx.Options, title)) return (null, null);
        var failed = ReleaseJob.FailedOf(await ctx.Board.Comments(n, ct), (await ctx.Board.Story(n, ct)).Body);
        if (failed is null) return (null, null);
        var (triage, refused) = RedTriage.Read(written, failed);
        if (triage is null) return (null, refused);
        var branch = ctx.Repo.DefaultBranch;
        var tests = new List<TriagedTest>();
        foreach (var test in triage.Tests)
        {
            if (test.Culprit is not { } named)
            {
                tests.Add(test);
                continue;
            }
            var whole = await Shell.Run("git", ["rev-parse", "--verify", "--quiet", $"{named}^{{commit}}"], dir);
            if (whole.ExitCode != 0 || (await Shell.Run("git", ["merge-base", "--is-ancestor", whole.Output.Trim(), $"origin/{branch}"], dir)).ExitCode != 0)
            {
                return (null, $"the culprit `{named}` of `{test.Test}` is no commit of `{branch}`");
            }
            if (await CulpritRevert.MovesPin(ctx.Repos, whole.Output.Trim(), dir, ct) is { } pinned)
            {
                return (null, HarnessTexts.Fill(ctx.Texts.CulpritMovesPin, ("sha", named), ("repo", pinned)));
            }
            tests.Add(test with { Culprit = whole.Output.Trim() });
        }
        return (triage with { Tests = tests }, null);
    }

    // `Blocked by __PART_<n>__`: a part's own word for an earlier one, which is linked by it.
    [GeneratedRegex(@"\bblocked\s+by\s+__PART_\d+__(?:(?:\s*,\s*(?:and\s+)?|\s+and\s+)__PART_\d+__)*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeclaresParts();

    // The refusal of parts whose words name a blocker, but for the `Blocked by` that links, and that left no `waits.txt`.
    string? UnfiledIn(IReadOnlyList<StoryPart> parts)
    {
        var unfiled = parts.SelectMany(p => WrittenBlockers.Unfiled($"{p.Body}\n{p.Comment}", p.Waits, ctx.Names.Key).Except(WrittenBlockers.Declared(p.Body, ctx.Names.Key))).Distinct().ToList();
        return unfiled.Count == 0 ? null : HarnessTexts.Fill(ctx.Texts.WaitsUnfiled, ("blockers", Refs(unfiled)));
    }

    // Of these blockers, the ones that wait for the story themselves, each with how (ReleaseIssues.WaitsFor).
    async Task<IReadOnlyDictionary<int, IReadOnlyList<int>>> Rings(int n, IReadOnlyList<int> blockers, CancellationToken ct)
    {
        var rings = new Dictionary<int, IReadOnlyList<int>>();
        if (blockers.All(b => b == n)) return rings;
        if (await ReleaseIssues.Around(ctx.Board, ctx.Repo, ctx.Options, n, ct, any: true, published: open => ReleaseBrief.PublishedOf(ctx, open, ct)) is not var (tree, _)) return rings;
        foreach (var blocker in blockers.Where(b => b != n))
        {
            if (tree.WaitsFor(blocker, n) is { } ring) rings[blocker] = ring;
        }
        return rings;
    }

    // Each part is filed under the story, inheriting its area and priority. The story's own move is the
    // Split event's (WorkerTypes).
    async Task<Ending> Split(int n, IReadOnlyList<StoryPart> parts, string dir, Func<string[], Task> post, CancellationToken ct)
    {
        var inherited = (await ctx.Board.Labels(n, ct)).Where(l => l == Labels.P1 || l.StartsWith(Labels.AreaPrefix, StringComparison.Ordinal)).ToList();
        var (filed, broke) = await FileParts(n, parts, inherited, child: true, dir, ct);
        if (broke is not null) return broke;
        await post(["Split"]);
        await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.SplitInto, ("parts", Refs(filed)))} {ctx.Texts.Signature}");
        return new Ending($"split into {Refs(filed)}", "Split");
    }

    // The story is built here, after what it needs in other repositories: each part, wearing the label
    // that routes it to its repository, is filed beside the story (never under it, or the story would be
    // an epic and never built), the story's own half is its new body, and it waits `blocked` on the
    // parts until they land, to be analyzed again against the tree that holds them. A part inherits
    // only the priority: the product's areas are the story's. The story's move is the Elsewhere event's.
    async Task<Ending> SendElsewhere(int n, string title, string body, string labels, IReadOnlyList<StoryPart> parts, IReadOnlyList<int> waits, Func<string[], Task> post, CancellationToken ct)
    {
        var board = ctx.Board;
        var inherited = (await board.Labels(n, ct)).Where(l => l == Labels.P1).ToList();
        var (filed, broke) = await FileParts(n, parts, inherited, child: false, null, ct);
        if (broke is not null) return broke;
        var own = StoryParts.Resolve(body, filed);
        await board.UpdateBody(n, own, ct);
        foreach (var label in SeatOutput.AllowedLabels(labels.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), await KnownLabels(ct))
            .Where(l => !Elsewhere.Any(r => r.Label == l)))
        {
            await board.AddLabels(n, label);
        }
        // Its own half is the default repository's: no label routes it away.
        foreach (var away in Elsewhere) await board.RemoveLabel(n, away.Label!);
        await post(["Elsewhere"]);
        await WrittenBlockers.Link(board, n, [.. waits, .. filed], ct, ctx.Repos);
        await Lifts.TakeOff(board, n, Labels.Stalled, ctx.Announced(Item), "Elsewhere", ctx.Texts);
        await board.Comment(n, $"{HarnessTexts.Fill(ReleaseJob.IsSuiteRed(ctx.Options, title) ? ctx.Texts.ElsewhereRed : ctx.Texts.ElsewhereInto, ("parts", Refs(filed)))} {ctx.Texts.Signature}\n{Markers.Elsewhere}\n{Markers.ElsewhereParts(filed)}");
        return new Ending($"built first elsewhere: {Refs(filed)}", "Elsewhere");
    }

    // The repository a part names by its label: exactly one of the routed ones.
    RepositoryOptions? RepositoryOf(StoryPart part)
    {
        var named = Elsewhere.Where(r => part.Labels.Contains(r.Label!, StringComparer.OrdinalIgnoreCase)).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    // A `stalled` that a builder's ending put on a story with a PR open, only so an analysis reads it (DevJob.Deliver),
    // is routing: it was labeled before the marker, and no voyage or analysis of the story died after it.
    async Task<bool> RoutedElsewhere(int n, CancellationToken ct)
    {
        var login = await ctx.Repo.Login(ct);
        var comments = await ctx.Board.Comments(n, ct);
        var asked = comments.Where(c => ctx.Markers.Says(c, Markers.ElsewhereAsked, login)).Select(c => c.At).DefaultIfEmpty().Max();
        var labeled = (await ctx.Board.LabeledAt(n, [Labels.Stalled], ct)).GetValueOrDefault(Labels.Stalled);
        return asked != default && labeled <= asked && !comments.Any(c => c.At > asked && (ctx.Markers.Says(c, Markers.Voyage, login) || ctx.Markers.Says(c, Markers.AnalysisDied, login)));
    }

    // The parts the story sent to other repositories that have not landed: while one stands, no more are filed.
    async Task<IReadOnlyList<int>> PartsAway(int n, CancellationToken ct)
    {
        var login = await ctx.Repo.Login(ct);
        var parts = (await ctx.Board.Comments(n, ct)).Where(c => ctx.Markers.Says(c, Markers.Elsewhere, login))
            .SelectMany(c => Markers.ElsewherePartsOf(c.Body)).Where(p => p != n).Distinct().ToList();
        var away = new List<int>();
        foreach (var part in parts)
        {
            if (!await WrittenBlockers.Landed(ctx.Board, part, ct, ctx.Repos)) away.Add(part);
        }
        return away;
    }

    // Held for a hand: `stalled` where the story stands, said with the mark no analysis takes it past until a
    // hand lifts the label. The Held event moves nothing.
    async Task<Ending> HoldForHand(int n, string said, CancellationToken ct)
    {
        await ctx.Board.HoldForHand(n, said, ct);
        return new Ending($"held for a hand until one lifts `{Labels.Stalled}`", "Held");
    }

    // A stall round's ready weighed against the stall read before it since a hand last acted: Still is that
    // stall's time when this is a later one and nothing moved between — no commit on a branch of the story, no
    // blocker of it landed —, else null. Read is the mark a ready of this stall carries. A stall a job that
    // broke put on is the machine's: neither weighed nor marked.
    async Task<(DateTimeOffset? Still, string? Read)> Weighed(int n, CancellationToken ct)
    {
        var board = ctx.Board;
        var login = await ctx.Repo.Login(ct);
        var comments = await board.Comments(n, ct);
        var stalledAt = (await board.LabeledAt(n, [Labels.Stalled], ct)).GetValueOrDefault(Labels.Stalled, DateTimeOffset.UtcNow);
        if (comments.Any(c => c.At >= stalledAt && ctx.Markers.Says(c, Markers.BrokeStalled, login))) return (null, null);
        var landed = new List<int>();
        foreach (var blocker in await board.BlockedBy(n, ct))
        {
            if (await WrittenBlockers.Landed(board, blocker, ct, ctx.Repos)) landed.Add(blocker);
        }
        var read = Markers.StallRead(stalledAt, landed);
        var since = await ctx.LastLift(n, ct);
        if (ctx.Markers.StallReadOf(comments, login, since) is not { } before) return (null, read);
        if (stalledAt.ToUnixTimeSeconds() <= before.Stalled.ToUnixTimeSeconds()) return (null, read);
        var moved = (await ctx.PushTimes(n, ct)).Any(p => p > before.Stalled) || landed.Except(before.Landed).Any();
        return (moved ? null : before.Stalled, read);
    }

    // Each part filed in order, so a later one can name an earlier one: a part that waits on another
    // story goes to Backlog blocked, and is analyzed once what it waits on has landed; one with its
    // refinery comment goes to Ready; any other to Analyze. A filing cut short is not sent again — the
    // next analysis would file the first parts twice — and holds the story for a hand. A part refined in full
    // says the tests its `tests.txt` lists on its own story, read against `checkout` when its labels build it
    // here; with none, every part is another repository's.
    async Task<(IReadOnlyList<int> Filed, Ending? Broke)> FileParts(int n, IReadOnlyList<StoryPart> parts, IReadOnlyList<string> inherited, bool child, string? checkout, CancellationToken ct)
    {
        var board = ctx.Board;
        var known = (await KnownLabels(ct)).ToList();
        var filed = new List<int>();
        try
        {
            foreach (var part in parts)
            {
                var body = StoryParts.Resolve(part.Body, filed);
                var refinery = StoryParts.Resolve(part.Comment, filed);
                var shaped = refinery.Trim().Length > 0;
                string[] labels = [.. inherited.Union(SeatOutput.AllowedLabels(part.Labels, known))];
                var story = await board.CreateStory(part.Title, body, labels, ct);
                filed.Add(story);
                if (child) await board.AddChild(n, story, ct);
                if (shaped) await board.Comment(story, JobContext.Stamped(refinery, Seat));
                if (shaped && ListedTests(part.Tests, ctx.Repos.RoutedBy(labels) == ctx.Repo ? checkout : null) is { } listed)
                {
                    await board.Comment(story, $"{ctx.Texts.PartTests}{(listed.Refused is null ? "" : $" {listed.Refused}")} {ctx.Texts.Signature}\n{StoryTests.Marker(listed.Accepted)}");
                }
                var named = Numbered(StoryParts.Resolve(part.Waits ?? "", filed), ctx.Names.Key).Numbers;
                var waits = await WrittenBlockers.Link(board, story, [.. named, .. WrittenBlockers.Declared(body, ctx.Names.Key)], ct, ctx.Repos);
                if (waits.Count == 0 && shaped) await Hold(story, part.Protected, ct);
                await board.SetStage(story, waits.Count > 0 ? Stages.Backlog : shaped ? Stages.Ready : Stages.Analyze, ct);
            }
        }
        catch (Exception e) when (filed.Count > 0 && e is ProviderException or HttpRequestException)
        {
            await board.AddLabels(n, Labels.Stalled, Labels.Ruling);
            await board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.SplitHalfMade, ("parts", Refs(filed)), ("error", e.Message))} {ctx.Texts.Signature}");
            return (filed, new Ending($"filing broke after {filed.Count} of {parts.Count} parts — stalled and ruling", Failed: true));
        }
        return (filed, null);
    }

    // The story an analysis asks for the root cause of the failure it shaped (`root/`: `title.txt`, `body.md`
    // and, where it has them, `labels.txt`), filed as a part is, beside the story and before everything, and
    // named on the failure's thread with its marker, whatever broke once it was created: a thread that names one
    // opens no second, which the job's log says, as it says a `root/` it cannot file and one the board refused
    // whole, which leaves the ready as it stands.
    async Task<Ending?> Root(int n, string outDir, string logPath, CancellationToken ct)
    {
        var dir = Path.Combine(outDir, "root");
        if (!Directory.Exists(dir)) return null;
        string Text(string file)
        {
            var path = Path.Combine(dir, file);
            return File.Exists(path) ? File.ReadAllText(path) : "";
        }
        var title = Text("title.txt").Trim();
        var body = Markers.StripStory(Text("body.md")).Trim();
        if (title.Length == 0 || title.Contains('\n') || body.Length == 0)
        {
            await File.AppendAllTextAsync(logPath, $"== {ctx.Names.Ref(n)}: its root/ holds no title of one line or no body — ignored\n", ct);
            return null;
        }
        var labels = Text("labels.txt").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var root = new StoryPart(title, $"{body}\n\n{HarnessTexts.Fill(ctx.Texts.RootOf, ("story", n))}", labels, "", "");
        IReadOnlyList<int> filed;
        Ending? broke;
        try
        {
            if (ctx.Markers.RootOf(await ctx.Board.Comments(n, ct), await ctx.Repo.Login(ct)) is { } opened)
            {
                await File.AppendAllTextAsync(logPath, $"== {ctx.Names.Ref(n)}: its root is #{opened} already — no second one is opened\n", ct);
                return null;
            }
            (filed, broke) = await FileParts(n, [root], [Labels.P1], child: false, null, ct);
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException)
        {
            await File.AppendAllTextAsync(logPath, $"== {ctx.Names.Ref(n)}: its root was not opened, the board refused it ({e.Message}) — the ready stands\n", ct);
            return null;
        }
        // Named before the break is answered: a thread that does not name the root it has opens a second one.
        if (filed.Count > 0)
        {
            try
            {
                await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.RootOpened, ("root", filed[0]))} {ctx.Texts.Signature}\n{Markers.Root(filed[0])}");
            }
            catch (Exception e) when (e is ProviderException or HttpRequestException)
            {
                await File.AppendAllTextAsync(logPath, $"== {ctx.Names.Ref(n)}: its root is #{filed[0]}, which the board refused to name on its thread ({e.Message})\n", ct);
            }
        }
        return broke;
    }

    // Whether the story is built in this repository once the ready's labels are on it (RepositorySet.RoutedBy):
    // those it wears and those the ready sets, less the routing the ready drops.
    async Task<bool> BuiltHere(int n, IReadOnlyList<string> allowed, CancellationToken ct)
    {
        var worn = (await ctx.Board.Labels(n, ct)).Union(allowed, StringComparer.OrdinalIgnoreCase).ToList();
        var left = worn.Except(StaleRouting(allowed, worn, Elsewhere.Select(r => r.Label!))).ToList();
        return await ctx.Repos.RoutedBy(n, left, ct) == ctx.Repo;
    }

    // The tests a `tests.txt` lists that the checkout holds — the project's folder with its project file
    // and, where a class is named, a source file under it that declares it — and what the harness says of the
    // lines it did not take. With no checkout the story is another repository's, whose tree is not here to
    // check against: every line that reads is taken. Null with no `tests.txt`: an earlier list stands.
    // A refused line is quoted without its backticks, and one that then holds an edge of an HTML comment is
    // counted instead: quoted, a seat's line could lay a marker in the harness's own comment.
    (IReadOnlyList<StoryTest> Accepted, string? Refused)? ListedTests(string? written, string? checkout)
    {
        if (written is null) return null;
        var (tests, unread) = StoryTests.Read(written);
        var accepted = checkout is null ? tests : tests.Where(t => InTree(checkout, t)).ToList();
        var refused = unread.Concat(tests.Except(accepted).Select(t => t.Class is null ? t.Project : $"{t.Project} {t.Class}")).Select(l => l.Replace("`", "")).ToList();
        var quoted = refused.Where(l => !l.Contains("<!--") && !l.Contains("-->")).ToList();
        var said = new List<string>();
        if (quoted.Count > 0) said.Add(HarnessTexts.Fill(ctx.Texts.TestsRefused, ("lines", Markers.StripStory(string.Join(", ", quoted.Select(l => $"`{l}`"))))));
        if (quoted.Count < refused.Count) said.Add(HarnessTexts.Fill(ctx.Texts.TestsUnquoted, ("count", refused.Count - quoted.Count)));
        return (accepted, said.Count == 0 ? null : string.Join(" ", said));
    }

    static bool InTree(string checkout, StoryTest test)
    {
        var folder = Path.Combine(checkout, test.Project);
        if (!Directory.Exists(folder) || !Directory.EnumerateFiles(folder, "*.csproj").Any()) return false;
        if (test.Class is not { } name) return true;
        var declared = new Regex($@"\bclass\s+{Regex.Escape(name)}\b");
        return Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Any(f => declared.IsMatch(File.ReadAllText(f)));
    }

    static string Refs(IEnumerable<int> stories)
    {
        return string.Join(", ", stories.Select(f => $"#{f}"));
    }

    // A story shaped to touch a path the screen holds waits for `allow-protected` instead of a voyage
    // the screen refuses.
    async Task Hold(int n, string listed, CancellationToken ct)
    {
        if (await Screen(n, listed, ct) is not { Count: > 0 } screened) return;
        await ctx.Board.AddLabels(n, Labels.Ruling, Labels.Screened);
        await ctx.Board.Comment(n, $"{HarnessTexts.Fill(ctx.Texts.ProtectedAhead, ("paths", string.Join(", ", screened.Select(f => $"`{f}`"))), ("label", Labels.AllowProtected))} {ctx.Texts.Signature}");
    }

    // The paths of the analyst's protected.txt the screen holds, none once a hand or the harness lifted it.
    async Task<IReadOnlyList<string>> Screen(int n, string listed, CancellationToken ct)
    {
        if (ctx.Options.AllowProtectedPaths || (await ctx.Board.Labels(n, ct)).Contains(Labels.AllowProtected)) return [];
        return SeatOutput.Protected(listed.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(p => p.Trim('`')), ctx.Options.ProtectedPaths).Distinct().ToList();
    }

    async Task<IEnumerable<string>> KnownLabels(CancellationToken ct)
    {
        return (await ctx.Board.KnownLabels(ct)).Where(l => l == Labels.NoWalk || (l == Labels.WalkOnTest && ctx.Options.HasRings) || Elsewhere.Any(r => r.Label == l) || l.StartsWith(Labels.AreaPrefix, StringComparison.Ordinal) || l.StartsWith(ctx.Agent.Driver + ":", StringComparison.Ordinal)
            || ctx.Options.AnalysisLabelPrefixes.Any(p => p.Length > 0 && l.StartsWith(p, StringComparison.Ordinal)));
    }
}
