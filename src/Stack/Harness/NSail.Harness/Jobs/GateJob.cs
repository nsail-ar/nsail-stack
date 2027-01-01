// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;
using NSail.Harness.Builds;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Jobs;

// The build gate, deterministic and the harness's own — never the builder's word: the PR's head
// merged with today's main, restored, built and tested (the affected set) by the project's gate
// command, or the repository's builder when the worker names none, in a slot the last build left warm. The verdict is a PR comment carrying the gate's marker
// (Markers) — the PR itself, readable by any harness — and, when the token may, a commit status too.
// A red one names what failed, and the planner sends the story to a round; a run out of time with
// nothing failed is none, and asks for its turn again (OutOfTime).
public sealed partial class GateJob(WorkItem item, JobContext ctx) : IJob
{
    public WorkItem Item { get; } = item;

    JobStep Step => ctx.StepOf(Item);

    // The PR's repository (a gated one's, RepositoryOptions.Gated), its slots and its build.
    IRepository Repo => ctx.RepoOf(Item);

    Workspace Workspace => ctx.WorkspaceOf(Repo);

    IBuilder? Builder => ctx.BuilderOf(Repo);

    // How long its build and tests may run, from the moment it holds its build turn.
    internal static TimeSpan Timeout(JobStep step)
    {
        return TimeSpan.FromMinutes(step.Minutes);
    }

    // The clock this run took, its step's minutes and a pin's browser suites' time: what a run out of it says.
    TimeSpan? _clock;

    int Minutes => (int)Math.Ceiling((_clock ?? Timeout(Step)).TotalMinutes);

    // A pin's gate that owes every browser suite of the fleet: its pin's version, the main it merged, its log,
    // the suites it ran, which its green names, and once judged, the run's output and checkout, which a red
    // filed after the pin landed quotes.
    internal sealed record WholeRun(string Version, string Main, string LogPath, IReadOnlyList<string> Ran, string Output = "", string Dir = "")
    {
        // What did not run to its end, each with why: with any, no red of it is excused into a green.
        public IReadOnlyList<string> Short { get; init; } = [];

        // How many tests red at its cut each suite it ran left out, by name: its green says so.
        public IReadOnlyDictionary<string, int> LeftOut { get; init; } = new Dictionary<string, int>();

        // Its failed tests run again on Main, without the pin; null when it failed none.
        public FailedAgain? Again { get; init; }

        // The failed tests that are main's own, once judged.
        public IReadOnlySet<string> Mains { get; init; } = new HashSet<string>();
    }

    // A release job's proof of its red's fix, run as its step under its build turn: this gate asks for none,
    // and gives one verdict, after its selected run.
    internal NamedTests? Proof { get; init; }

    // The red's named tests on the merged tree, run before the gate's own: their run, what the verdict says of
    // them, and whether one is gone by its name.
    internal delegate Task<(ShellResult Result, string Said, bool Gone)> NamedTests(string dir, TextWriter log, CancellationToken ct);

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        var prNumber = Item.Pr!.Value;
        var log = ctx.Logs.CreateLogger($"gate{ctx.Where(Repo)}#{prNumber}");
        var pr = await Repo.Pr(prNumber, ct);
        if (!pr.Open) return new JobOutcome($"PR #{prNumber} is not open", Idle: true);
        var sha = pr.HeadSha;
        // A pin's PR: one main has caught up with, or that no longer merges with it, meets main first
        // (PinMeets); a verdict at its head, found or given here, is what lands it or sends its red on.
        var home = ctx.Repos.IsDefault(Repo.Name);
        var bump = Item.Story is null && home ? ctx.Repos.BumpOf(pr.HeadRef) : null;
        var pins = new PinBumps(ctx);
        if (bump is { } stale)
        {
            var at = await pins.PinnedAt(stale.Pin, stale.Version, ct);
            if (at is not null && pr.Commits <= 1)
            {
                return await pins.Close(pr, HarnessTexts.Fill(ctx.Texts.BumpBehind, ("file", stale.Pin.File), ("at", at), ("version", stale.Version)), $"main pins {at} already", ct);
            }
            if ((at is not null || pr.Conflicting) && await new PinMeets(ctx, Repo).Meet(pr, stale, at, slot, log, ct) is { } met) return met;
        }
        // The plan read the thread before this job held the story: another harness may have judged the head since.
        var bodies = await Bodies(prNumber, ct);
        if (Standing(bodies) is { } said)
        {
            if (bump is { } judged) return await pins.Land(pr, judged, said, bodies, log, ct, at => new PinMeets(ctx, Repo).Worked(pr, judged, slot, at));
            log.LogInformation("PR #{Pr}: {Said} at {Sha} already — no gate", prNumber, said, sha[..8]);
            return new JobOutcome($"{said.ToString().ToLowerInvariant()} at {sha[..8]} already — no gate", Idle: true);
        }

        // A pin's gate never says green with a browser suite of the fleet skipped: it is not run at all.
        if (bump is { } owed && PinSuites.Skipped(ctx.Options, Repo.Name, Step.Command is not null) is { Count: > 0 } skipped)
        {
            var names = string.Join(", ", skipped.Select(s => s.Project));
            log.LogWarning("PR #{Pr}: pin to {Version} not gated at {Sha} — it would skip {Suites}", prNumber, owed.Version, sha[..8], names);
            await File.AppendAllTextAsync(logPath, $"== pin to {owed.Version} not gated at {sha[..8]}: it would skip {names}\n", ct);
            return new JobOutcome($"pin to {owed.Version} not gated — it would skip {names}", Idle: true);
        }
        var outcome = await Judged(prNumber, sha, OntoOf(pr), bump, slot, logPath, log, ct);
        if (bump is { } gated && !outcome.Idle && await Bodies(prNumber, ct) is var now && Standing(now) is { } verdict)
        {
            return await pins.Land(pr, gated, verdict, now, log, ct, at => new PinMeets(ctx, Repo).Worked(pr, gated, slot, at));
        }
        return outcome;

        // A pin's green that ran less than every suite is no verdict to land on: its head is gated whole.
        CiState? Standing(IReadOnlyList<string> thread)
        {
            var word = Markers.VerdictAt(thread, sha);
            return bump is null ? word : PinBumps.Standing(ctx.Options, word, thread, sha);
        }
    }

    // The branch the head is merged with: the one the PR merges into (a pin's
    // for the red its tests left), the default branch when it names none.
    internal string OntoOf(Repositories.PullRequest pr)
    {
        return pr.Base.Length == 0 || pr.Base == Repo.DefaultBranch ? Repo.DefaultBranch : pr.Base;
    }

    async Task<JobOutcome> Judged(int prNumber, string sha, string onto, (PinOptions Pin, string Repository, string Version)? bump, int slot, string logPath, ILogger log, CancellationToken ct)
    {
        try
        {
            return await Gate(prNumber, sha, onto, bump, slot, logPath, log, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && IsOwnRed(e))
        {
            var unreadable = InCheckout(e.Message, Workspace.SlotPath(slot));
            return await Verdict(prNumber, sha, green: false, HarnessTexts.Fill(ctx.Texts.GateRed, ("why", ctx.Texts.GateUnreadable)), unreadable,
                "red", new JobOutcome($"red — {unreadable}", Failed: true), log, ct);
        }
        // A fault of the machine is said in its log alone, and a saturated run already wrote its own comment
        // (HarnessLoop.Sail).
        catch (Exception e) when (!ct.IsCancellationRequested && e is not (WorkspaceFault or SharedStepException or MachineSaturated) && !JobEnding.IsMachines(e))
        {
            // Infrastructure is not the PR's red: the comment carries no gate marker and no status is set,
            // so the head stays ungated and the next pass gates it again.
            await Broke(prNumber, sha, e.Message, log);
            throw;
        }
    }

    async Task<IReadOnlyList<string>> Bodies(int prNumber, CancellationToken ct)
    {
        return [.. ctx.Markers.Bodies(await Repo.Thread(prNumber, ct), await Repo.Login(ct))];
    }

    // A message as the checkout would say it: the slot's own path is the machine's, never the PR's to read.
    internal static string InCheckout(string message, string dir)
    {
        var root = dir.TrimEnd('/', '\\');
        foreach (var form in new[] { root, root.Replace('\\', '/'), root.Replace('/', '\\') })
        {
            message = message.Replace(form + "/", "", StringComparison.Ordinal).Replace(form + "\\", "", StringComparison.Ordinal).Replace(form, "", StringComparison.Ordinal);
        }
        return message;
    }

    // The builder reads the PR's own files (solution, projects) before it builds: a malformed project or
    // a missing solution is the PR's red, before anything reads it as the machine's; any other exception (git, provider, disk) is infrastructure.
    internal static bool IsOwnRed(Exception e)
    {
        return e is System.Xml.XmlException or FileNotFoundException or DirectoryNotFoundException;
    }

    // A pin's PR (pin) runs every browser suite whole besides (GateSuites.Whole): under a suite's build
    // turn, as its cut does, and with the minutes its cuts took for them added to its clock. A worker's
    // Command gates the default repository by itself and runs none of them.
    async Task<JobOutcome> Gate(int prNumber, string sha, string onto, (PinOptions Pin, string Repository, string Version)? bump, int slot, string logPath, ILogger log, CancellationToken ct)
    {
        var command = Step.Command is { } own && ctx.Repos.IsDefault(Repo.Name) ? own : null;
        var pin = bump is not null && command is null;
        // Straight to the PR's head: in the slot its builder built it in, only what main brought is new.
        var dir = await Workspace.Prepare(slot, sha);
        await using var w = new StreamWriter(logPath, append: true) { AutoFlush = true };
        await w.WriteLineAsync($"== gate{ctx.Where(Repo)} PR #{prNumber} at {sha[..8]} on {ctx.Options.Machine} slot {slot}");

        Onto = onto;
        var tip = onto == Repo.DefaultBranch ? Workspace.Tip : $"origin/{onto}";
        var main = await Shell.Git(ct, dir, "rev-parse", tip);
        // A head for the default branch goes on top of the approved heads before it (MergeQueue): the tests are
        // the ones its own change touches, on the stack it will land on.
        var (stacked, onStack) = onto == Repo.DefaultBranch ? await Stack(dir, sha, main, Markers.Ahead(Item.Ahead), w) : ([], null);
        var merge = onStack is null ? await Shell.Run("git", ["merge", "--no-edit", "-q", tip], dir, log: w) : new ShellResult(0, "", false);
        if (merge.ExitCode != 0)
        {
            await Shell.Run("git", ["merge", "--abort"], dir);
            // A pin's conflict the code host has not read yet is no red: it meets main as one it has read.
            if (bump is { } moved && await new PinMeets(ctx, Repo).Meet(await Repo.Pr(prNumber, ct), moved, null, slot, log, ct) is { } met) return met;
            return await Verdict(prNumber, sha, green: false, HarnessTexts.Fill(ctx.Texts.GateConflict, ("base", onto)), null, "red", new JobOutcome($"red — conflicts with {onto}", Failed: true), log, ct, own: false);
        }
        var tree = await Shell.Git(ct, dir, "rev-parse", "HEAD^{tree}");

        // The gate takes its build turn before its clock starts: time waiting in line is not the build's.
        var suites = pin ? SuitesTime(ctx.Options, Repo.Name) : TimeSpan.Zero;
        var lease = Proof is not null ? null : await ctx.Leases.Acquire(JobContext.HolderOf(Item), Planner.Rank(Item.Tier), pin ? BuildTurn.Suite : BuildTurn.Gate, ct, beyond: suites);
        var clock = Timeout(Step) + suites;
        _clock = clock;
        ShellResult result;
        var named = "";
        WholeRun? whole = null;
        GateSuites? extra = null;
        var stackMarker = Markers.GateStack(sha, tree, stacked);
        // The green said before the selected run, which then goes on beside the review.
        var early = false;
        using var cut = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var closed = false;
        Task watching = Task.CompletedTask;
        try
        {
            if (pin)
            {
                watching = Task.Run(async () =>
                {
                    closed = await Closed(prNumber, log, cut.Token);
                    if (closed) await cut.CancelAsync();
                });
            }
            // The log moves as the turn comes: its silence while in line is not the build's (JobActivity).
            await w.WriteLineAsync("== build turn taken");
            var env = await ctx.LaneEnv(DateTimeOffset.UtcNow + clock, Item, Step, ct, runsCode: true);
            env["HARNESS_LEASE_HELD"] = "1";
            env["GATE_WORK"] = Path.Combine(ctx.Options.WorkRoot, "gate", $"slot-{slot}");
            env["TEST_OUTPUT"] = Path.Combine(env["GATE_WORK"], "test-output.txt");
            Directory.CreateDirectory(env["GATE_WORK"]);
            if (Proof is { } tests)
            {
                (result, named, var gone) = await tests(dir, w, ct);
                if (gone) stackMarker += $"\n{Markers.NamedGone(sha)}";
                if (result.ExitCode != 0) return await Judge(prNumber, sha, main, dir, result, log, ct, stackMarker, covered: named);
            }
            // A worker's Command is the default repository's gate; a gated one's is its own Build.
            if (command is not null)
            {
                result = await ctx.Run(command, [onStack ?? main], dir, env, Timeout(Step), w, ct, keep: Keeper(IsKeptLine), runsCode: true);
            }
            else
            {
                extra = await Suites(dir, env, clock, pin, w, cut.Token);
                var until = DateTimeOffset.UtcNow + clock;
                Func<IReadOnlyList<SelectedPiece>, Task<bool>>? owed = pin || Item.Story is null || Proof is not null ? null : async fit =>
                {
                    early = await Owed(prNumber, sha, main, stackMarker, fit, DateTimeOffset.UtcNow + clock, log, ct);
                    if (early && !await ctx.LetGo(Item)) log.LogInformation("PR #{Pr}: the story's lock stays the gate's while its selected run goes on", prNumber);
                    return early;
                };
                result = await Builder!.Gate(dir, onStack ?? main, env, clock, w, cut.Token, ctx.Options.RunCodeAs, extra, owed);
                if (closed) return await Ended(bump!.Value.Version, sha, w, log);
                if (pin && extra is not null && PinSuites.Fleet(ctx.Options).Count > 0)
                {
                    whole = new WholeRun(bump!.Value.Version, main, logPath, extra.Every.Ran, result.Output, dir)
                    {
                        Short = extra.Every.Reached ? extra.Every.Short : [ctx.Texts.GatePinSuitesUnreached],
                        LeftOut = extra.Every.LeftOut,
                        Again = result.ExitCode == 0 ? null : await Again(result, main, dir, extra, env, until, w, cut.Token),
                    };
                }
            }
        }
        catch (OperationCanceledException) when (closed && !ct.IsCancellationRequested)
        {
            return await Ended(bump!.Value.Version, sha, w, log);
        }
        finally
        {
            await cut.CancelAsync();
            await watching;
            if (lease is not null) ctx.Leases.Release(lease.Id);
        }
        // A close since the watch's last read says nothing either.
        if (pin && await Read(prNumber, log, ct) is { Open: false, Merged: false }) return await Ended(bump!.Value.Version, sha, w, log);
        var covered = extra is null || pin || !extra.Selected.Made ? null : Covered(extra.Selected, ctx.Texts, ctx.Repos.OptionsOf(Repo).Build?.GateMinutes ?? 0);
        if (named.Length > 0) covered = $"{named} {covered}".TrimEnd();
        if (early) return await SelectedVerdict(prNumber, sha, main, dir, result, covered!, log, ct);
        return await Judge(prNumber, sha, main, dir, result, log, ct, stackMarker, whole, covered);
    }

    // A pin's PR closed unmerged lands nothing: its run ends, and the log says so alone.
    async Task<JobOutcome> Ended(string version, string sha, TextWriter w, ILogger log)
    {
        var outcome = $"pin to {version} at {sha[..8]} — its PR closed unmerged, ended";
        log.LogWarning("{Outcome}", outcome);
        await w.WriteLineAsync($"== {outcome}");
        return new JobOutcome(outcome, Idle: true);
    }

    // Whether the pin's PR is closed unmerged, asked every PinWatch until it is, or merged (its run goes on
    // whole).
    async Task<bool> Closed(int prNumber, ILogger log, CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(ctx.PinWatch, ct);
                var now = await Read(prNumber, log, ct);
                if (now is { Merged: true }) return false;
                if (now is { Open: false }) return true;
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    // The PR as it stands, null when it does not read: a failed read never ends a run.
    async Task<Repositories.PullRequest?> Read(int prNumber, ILogger log, CancellationToken ct)
    {
        try
        {
            return await Repo.Pr(prNumber, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log.LogDebug("PR #{Pr}: its state does not read ({Error}), the run goes on", prNumber, e.Message);
            return null;
        }
    }

    // A pin's failed tests once more on the main it merged, without it, under the turn and on the clock the
    // whole run left; null with no failed test, or when main's own gate reported them all. A check that
    // breaks says nothing of any test: the whole run's hours stand, and every red is the pin's. A test that
    // did not end is not tried: its suite is short whatever main says, and hung again it would spend the clock.
    async Task<FailedAgain?> Again(ShellResult result, string main, string dir, GateSuites suites, IDictionary<string, string> env, DateTimeOffset until, TextWriter w, CancellationToken ct)
    {
        var failed = FailureSet(result.Output, dir);
        if (!failed.Any(IsTest)) return null;
        if (until <= DateTimeOffset.UtcNow) return FailedAgain.NotRun("no time was left on the gate's clock");
        try
        {
            if (await AllMains(failed, main, ct)) return null;
            var unended = DotNetBuilder.Unended(result.Output).Select(t => $"Failed {t}").Where(failed.Contains).ToHashSet();
            var why = $"not tried, for they did not end in the pin's run: {Named(unended, NamedMost)}";
            failed = failed.Except(unended).ToHashSet();
            if (!failed.Any(IsTest)) return FailedAgain.NotRun(why);
            await w.WriteLineAsync($"== the {failed.Count} failed test(s) once more on main at {main[..8]}, without the pin");
            await Shell.Git(ct, dir, "checkout", "-q", "--detach", "-f", main);
            await Shell.Git(ct, dir, "clean", "-ffd", "-q");
            var again = await FailedAgain.Run(Builder!, dir, failed, suites.Browser, env, until, w, ct, ctx.Options.RunCodeAs);
            if (unended.Count > 0) again = again with { Unsaid = [.. again.Unsaid, why] };
            await w.WriteLineAsync($"== red on main too: {again.Red.Count} of {failed.Count}{string.Concat(again.Unsaid.Select(u => $"; {u}"))}");
            return again;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            await w.WriteLineAsync($"== the check on main broke: {e.Message}");
            return FailedAgain.NotRun($"it broke ({InCheckout(e.Message.Split('\n')[0].Trim(), dir)})");
        }
    }

    static bool IsTest(string failure)
    {
        return failure.StartsWith("Failed ", StringComparison.Ordinal);
    }

    // What the release workers' last whole runs left for this repository (SuiteRecord): the integration
    // suite's, and each browser suite's with the environment its worker runs it in — the gate's own,
    // the worker's variables over it. A PR's gate reads each suite's newest record, the fleet's or this
    // disk's (the disk's alone when the fleet's do not read), whether its worker runs here or not, and names
    // the fleet's browser suites none records; a suite whose worker's Reachable endpoint does not answer
    // here is one this machine cannot run, the integration projects whether a record names them or not. A
    // pin's reads this disk's records of the workers enabled here alone, and comes here only with one for
    // each suite of the fleet (PinSuites.Skipped), run where the fleet names it. A story's PR carries the tests its
    // analysis listed. None when the repository's Build asks the gate for neither and the PR is no pin's.
    async Task<GateSuites?> Suites(string dir, IDictionary<string, string> env, TimeSpan clock, bool pin, TextWriter w, CancellationToken ct)
    {
        if (ctx.Repos.OptionsOf(Repo).Build is not { } build || (!pin && !build.GateIntegration && build.GateMinutes <= 0)) return null;
        IReadOnlyList<SuiteRecord>? fleet = null;
        if (!pin)
        {
            var (read, unread) = await FleetRecords.Read(dir, Workspace.Url, Workspace.Guard, ct);
            if (unread is not null) await w.WriteLineAsync($"== the fleet's suite records do not read ({unread}): the gate selects by this machine's");
            fleet = read;
        }
        var records = Readable(ctx.Options, SuiteRecords.Load(ctx.Options.WorkRoot, Repo.Name), fleet);
        var named = pin ? PinSuites.Fleet(ctx.Options).ToDictionary(s => s.Worker, s => s.Suite) : [];
        SuiteRecord? integration = null;
        var browser = new List<GateSuite>();
        foreach (var record in records)
        {
            var worker = ctx.Options.Workers[record.Worker];
            if (record.Suite is null)
            {
                integration = record;
                continue;
            }
            if (!pin && build.GateMinutes <= 0) continue;
            var unable = pin ? null : await Unable(ctx.Options, worker, ctx.Texts, ct);
            var variables = new Dictionary<string, string>(Step.Variables);
            foreach (var (name, value) in worker.Variables) variables[name] = value;
            var own = await ctx.LaneEnv(DateTimeOffset.UtcNow + clock, Item, Step with { Variables = variables }, ct, runsCode: true);
            foreach (var name in new[] { "HARNESS_LEASE_HELD", "GATE_WORK", "TEST_OUTPUT" }) own[name] = env[name];
            browser.Add(new GateSuite(named.TryGetValue(record.Worker, out var suite) ? record with { Suite = suite } : record, own, unable));
        }
        var integrationUnable = pin || !build.GateIntegration ? null : await IntegrationUnable(ctx.Options, Repo.Name, integration, ctx.Texts, ct);
        var unrecorded = pin || build.GateMinutes <= 0 ? [] : Unrecorded(ctx.Options, Repo.Name, records);
        return new GateSuites(integration, browser, pin) { Unrecorded = unrecorded, IntegrationUnable = integrationUnable, Listed = pin ? [] : await Listed(ct) };
    }

    // The tests the analysis of the PR's story listed, as the newest word of this harness or another of
    // the fleet on the story's thread says them (StoryTests): a list in anyone else's comment is none. None
    // for a PR of no story, or a story whose analysis listed none.
    internal async Task<IReadOnlyList<StoryTest>> Listed(CancellationToken ct)
    {
        if (Item.Story is not { } story) return [];
        var login = await ctx.Repo.Login(ct);
        return StoryTests.Of((await ctx.Board.Comments(story, ct)).Where(c => ctx.Markers.Wrote(c, login)).OrderBy(c => c.At).Select(c => c.Body)) ?? [];
    }

    // The records a gate selects by: a PR's (fleet given) each worker's newest of this disk's and the
    // fleet's, its worker enabled here or not; a pin's (no fleet) this disk's of the workers enabled here.
    // A record whose worker the configuration no longer names is not read.
    internal static IReadOnlyList<SuiteRecord> Readable(HarnessOptions options, IReadOnlyList<SuiteRecord> disk, IReadOnlyList<SuiteRecord>? fleet)
    {
        var records = fleet is null ? disk : SuiteRecords.Newest(disk, fleet);
        return records.Where(r => options.Workers.TryGetValue(r.Worker, out var worker) && (fleet is not null || worker.Enabled)).ToList();
    }

    // The repository's browser suites of the fleet that no record names.
    internal static IReadOnlyList<string> Unrecorded(HarnessOptions options, string repo, IReadOnlyList<SuiteRecord> records)
    {
        var recorded = records.Select(r => r.Worker).ToHashSet(StringComparer.Ordinal);
        return PinSuites.Fleet(options, repo).Where(s => !recorded.Contains(s.Worker)).Select(s => s.Suite).ToList();
    }

    // Why this machine cannot run the repository's integration projects: the endpoints of the worker that
    // recorded them, or with no record of them, of each integration worker the configuration names for the
    // repository, none of which answers here. Null when one can run them, or none is named.
    internal static async Task<string?> IntegrationUnable(HarnessOptions options, string repo, SuiteRecord? record, HarnessTexts texts, CancellationToken ct)
    {
        var workers = record is not null
            ? [options.Workers[record.Worker]]
            : options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase) && w.Integration
                && (w.Repository == repo || (w.Repository is null && repo == options.DefaultRepository.Name))).ToList();
        string? first = null;
        foreach (var worker in workers)
        {
            if (await Unable(options, worker, texts, ct) is not { } why) return null;
            first ??= why;
        }
        return first;
    }

    // Why this machine cannot run a worker's suite: an endpoint its When names as Reachable, itself or
    // through a condition it uses, that does not answer here. Null when every one answers.
    internal static async Task<string?> Unable(HarnessOptions options, WorkerOptions worker, HarnessTexts texts, CancellationToken ct)
    {
        var endpoints = worker.When.Use.Select(u => options.Conditions.GetValueOrDefault(u)).OfType<WhenOptions>().Append(worker.When).SelectMany(c => c.Reachable).Distinct().ToList();
        var down = await HarnessLoop.Down(endpoints, ct);
        return down.Count == 0 ? null : HarnessTexts.Fill(texts.GateUnreachable, ("endpoint", string.Join(", ", down)));
    }

    // The time a pin's gate adds to its clock: what the cuts' last whole runs of the repository's browser
    // suites took, and one hang cut, so a test that hangs in the last of them is named before the clock ends.
    internal static TimeSpan SuitesTime(HarnessOptions options, string repo)
    {
        var seconds = SuiteRecords.Load(options.WorkRoot, repo)
            .Where(r => r.Suite is not null && options.Workers.TryGetValue(r.Worker, out var worker) && worker.Enabled)
            .Sum(r => r.Classes.Values.Sum(c => c.Seconds));
        return seconds > 0 ? TimeSpan.FromSeconds(seconds) + TimeSpan.FromMinutes(DotNetBuilder.SuiteHangMinutes) : TimeSpan.Zero;
    }

    // The approved heads before this one (WorkItem.Ahead) merged onto main in their order, each one that
    // does not merge left out, then the head itself on top: the stack's commit before the head, or null
    // with nothing stacked, or when the head does not merge onto the stack — then it is gated on main
    // alone, and its green lapses once what it did not merge with lands.
    internal static async Task<(IReadOnlyList<(int Pr, string Sha)> Stacked, string? OnStack)> Stack(string dir, string sha, string main, IReadOnlyList<(int Pr, string Sha)> ahead, TextWriter w)
    {
        if (ahead.Count == 0) return ([], null);
        await Shell.Git(dir, "checkout", "-q", "--detach", "-f", main);
        var stacked = new List<(int, string)>();
        foreach (var (pr, head) in ahead)
        {
            if ((await Shell.Run("git", ["merge", "--no-edit", "-q", head], dir, log: w)).ExitCode == 0)
            {
                stacked.Add((pr, head));
                continue;
            }
            await Shell.Run("git", ["merge", "--abort"], dir);
            await w.WriteLineAsync($"== #{pr} at {head[..Math.Min(8, head.Length)]} left out of the stack: it does not merge");
        }
        if (stacked.Count == 0)
        {
            await Shell.Git(dir, "checkout", "-q", "--detach", "-f", sha);
            return ([], null);
        }
        var onStack = await Shell.Git(dir, "rev-parse", "HEAD");
        if ((await Shell.Run("git", ["merge", "--no-edit", "-q", sha], dir, log: w)).ExitCode == 0)
        {
            await w.WriteLineAsync($"== stacked on the queue: {string.Join(", ", stacked.Select(s => $"#{s.Item1}"))}");
            return (stacked, onStack);
        }
        await Shell.Run("git", ["merge", "--abort"], dir);
        await w.WriteLineAsync("== the head does not merge onto the queue: gated on main alone");
        await Shell.Git(dir, "checkout", "-q", "--detach", "-f", sha);
        return ([], null);
    }

    // The branch the PR merges into, once the job read it.
    internal string? Onto { get; set; }

    // A red that is all main's own, as main's gate reported it at that head; the red-main story's own PR has none.
    // A PR into a line's branch never waits for main: its base moves by no fix of main's, though it may stand
    // on a commit main's gate found red.
    async Task<bool> AllMains(IReadOnlySet<string> failures, string main, CancellationToken ct)
    {
        return failures.Count > 0 && ctx.Repos.IsDefault(Repo.Name) && (Onto is null || !ReleaseJob.IsLineBranch(Onto)) && await MainGateJob.RedAt(ctx, main, ct) is { } mains && failures.IsSubsetOf(mains) && !await FixesMain(ct);
    }

    // Whether the PR is the fix of a red main: its story is one main's gate filed.
    async Task<bool> FixesMain(CancellationToken ct)
    {
        return Item.Story is { } story && (await ctx.Board.Story(story, ct)).Title.StartsWith(ctx.Texts.MainRedTitle, StringComparison.Ordinal);
    }

    // What a run says of the head. A clock run out on a machine the kernel reports saturated is the
    // machine's, however many at the head (Saturated). Any other run out of time with nothing red is no verdict
    // either (OutOfTime). A pin's whole run (whole)
    // that failed only tests main has red without it is green once every suite ran to its end.
    internal async Task<JobOutcome> Judge(int prNumber, string sha, string main, string dir, ShellResult result, ILogger log, CancellationToken ct, string? stack = null, WholeRun? whole = null, string? covered = null)
    {
        var failures = FailureSet(result.Output, dir);
        var timed = whole is null ? null : whole with { Output = result.Output, Dir = dir };
        if (await Saturated(prNumber, sha, result, failures.Count > 0, log, ct, timed) is { } dropped) return dropped;
        if (result.ExitCode == 0)
        {
            if (whole is { Short.Count: 0 }) return await WholeGreen(whole, ctx.Texts.GateGreen);
            var text = covered is null ? ctx.Texts.GateGreen : $"{ctx.Texts.GateGreen} {covered}";
            // A green short of a suite is no whole run's, and says which and why.
            if (whole is not null) text = $"{text} {HarnessTexts.Fill(ctx.Texts.GatePinShort, ("suites", string.Join("; ", whole.Short)))}";
            return await Verdict(prNumber, sha, green: true, text, null, "green", new JobOutcome("green"), log, ct, main, marker: stack);
        }
        if (result.TimedOut && failures.Count == 0) return await OutOfTime(prNumber, sha, result.Output, log, ct, timed);
        // A red that is all main's own is not the PR's round: it waits for main to move. The red-main
        // story's own PR is the one that moves it: main's red is its work, whatever part of it the PR
        // already carries, so its red is its round.
        if (await AllMains(failures, main, ct)) return await Waits(prNumber, sha, main, log, ct, whole: timed);
        var why = ctx.Texts.GateRedTests;
        var outcome = new JobOutcome($"red — {why}", Failed: true);
        if (timed is not null) return await WholeRed(timed);
        var red = HarnessTexts.Fill(ctx.Texts.GateRed, ("why", why));
        return await Verdict(prNumber, sha, green: false, covered is null ? red : $"{covered} {red}", Failures(result.Output),
            "red", outcome, log, ct, marker: Markers.GateFailed(sha, main, failures), failed: failures, said: DetailOf(ctx.Texts, result.Output, dir));

        // It names each browser suite it ran, with how many tests red at its cut it left out, when any,
        // and says it ran them all, or that the tree holds none.
        async Task<JobOutcome> WholeGreen(WholeRun run, string words)
        {
            var suites = run.Ran.Select(s => run.LeftOut.TryGetValue(s, out var left) && left > 0 ? HarnessTexts.Fill(ctx.Texts.GateSuiteLeftOut, ("suite", s), ("tests", left)) : s);
            var ran = run.Ran.Count == 0 ? ctx.Texts.GateSuitesNone : HarnessTexts.Fill(ctx.Texts.GateSuitesRun, ("suites", string.Join(", ", suites)));
            return await Verdict(prNumber, sha, green: true, $"{words} {ran}", null, "green", new JobOutcome("green"), log, ct, main,
                marker: stack is null ? Markers.GateWhole(sha) : $"{stack}\n{Markers.GateWhole(sha)}", whole: run);
        }

        // The pin's own failed tests are its red; with none, whatever kept a suite from its end is.
        async Task<JobOutcome> WholeRed(WholeRun run)
        {
            IReadOnlySet<string> mains = run.Again is { } again ? failures.Where(again.Red.Contains).ToHashSet() : new HashSet<string>();
            IReadOnlySet<string> own = failures.Except(mains).ToHashSet();
            run = run with { Mains = mains };
            var at = main[..Math.Min(8, main.Length)];
            if (mains.Count > 0 && own.Count == 0 && run.Short.Count == 0)
            {
                return await WholeGreen(run, HarnessTexts.Fill(ctx.Texts.GatePinMainsOnly, ("main", at), ("tests", Named(mains, NamedMost))));
            }
            var said = new List<string>();
            if (mains.Count > 0) said.Add(HarnessTexts.Fill(ctx.Texts.GatePinMains, ("main", at), ("tests", Named(mains, NamedMost))));
            if (run.Again is { Unsaid.Count: > 0 } check) said.Add(HarnessTexts.Fill(check.Ran ? ctx.Texts.GatePinUncheckedPart : ctx.Texts.GatePinUnchecked, ("why", string.Join("; ", check.Unsaid))));
            string detail;
            var words = "";
            if (mains.Count > 0 && own.Count == 0)
            {
                said.Add(ctx.Texts.GatePinShortOnly);
                var errors = result.Output.Split('\n').Where(l => BuildError().IsMatch(l)).Select(l => l.Trim()).Distinct().Take(30);
                detail = string.Join('\n', run.Short.Concat(errors));
            }
            else
            {
                if (run.Short.Count > 0) said.Add(HarnessTexts.Fill(ctx.Texts.GatePinShort, ("suites", string.Join("; ", run.Short))));
                said.Add(HarnessTexts.Fill(ctx.Texts.GateRed, ("why", why)));
                var output = mains.Count == 0 ? result.Output : Only(result.Output, name => !mains.Contains(FailureOf(name, dir)));
                detail = Failures(output);
                words = DetailOf(ctx.Texts, output, dir);
            }
            var named = own.Count > 0 ? own : run.Short.ToHashSet();
            return await Verdict(prNumber, sha, green: false, string.Join(' ', said), detail, "red", outcome, log, ct, marker: Markers.GateFailed(sha, main, named), failed: named, said: words, whole: run);
        }
    }

    // A run out of time on a machine the kernel reports saturated ends the job on the machine: no verdict, no status,
    // and the head is gated again after the backoff. Said on the PR once per head, and again with a green it takes
    // back. With a test red it is the machine's once per head, and never over a pin's green that ran less. Null for
    // a run that is not its; the drop where the head holds another verdict.
    async Task<JobOutcome?> Saturated(int prNumber, string sha, ShellResult result, bool red, ILogger log, CancellationToken ct, WholeRun? whole = null, string? over = null)
    {
        if (!result.TimedOut || ctx.Options.Pressure.Saturated(ctx.Pressure.Read()) is not { } reading) return null;
        var bodies = await Bodies(prNumber, ct);
        var said = Markers.SaturatedAt(bodies, sha);
        if (red && (said || whole is not null && Thin(bodies, sha))) return null;
        var (lapse, ended) = await TakenBack(prNumber, sha, bodies, "a run out of time", log, ct, whole, over);
        if (ended is not null) return ended;
        var error = HarnessTexts.Fill(ctx.Texts.GateSaturated, ("minutes", Minutes), ("reading", reading));
        if (!said || lapse is not null) await Broke(prNumber, sha, error, log, lapse is null ? Markers.GateSaturated(sha) : $"{lapse}\n{Markers.GateSaturated(sha)}");
        throw new MachineSaturated(error, reading);
    }

    // How many tests or classes a verdict names one by one in one list.
    const int NamedMost = 200;

    // A failed test as the failure set holds it, from the name a run's output gave it.
    static string FailureOf(string name, string dir)
    {
        return FailureSet($"Failed {name}", dir).FirstOrDefault() ?? "";
    }

    // The green of the build and unit tests, said before the selected run: it names what that run will
    // run and owes its word by `until`. False when the head was judged meanwhile: nothing more runs.
    async Task<bool> Owed(int prNumber, string sha, string main, string stack, IReadOnlyList<SelectedPiece> fit, DateTimeOffset until, ILogger log, CancellationToken ct)
    {
        var text = $"{ctx.Texts.GateGreen} {HarnessTexts.Fill(ctx.Texts.GateSelectedOwed, ("ran", string.Join(", ", fit.Select(p => Path.GetFileNameWithoutExtension(p.Name)).Distinct())), ("minutes", (fit.Sum(p => p.Seconds) / 60).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)))}";
        var outcome = await Verdict(prNumber, sha, green: true, text, null, "green", new JobOutcome("green"), log, ct, main, marker: $"{stack}\n{Markers.SelectedOwed(sha, until)}");
        return !outcome.Idle;
    }

    // The selected run's own word, after the green it was owed by: green says what it covered; red takes
    // the green back and is the head's red, its round's work order, unless it is all main's own, which
    // waits for main to move as a gate's red does; one out of its clock ends as Judge's does, and takes the
    // green it was owed by back with what it says, so the head is gated again.
    internal async Task<JobOutcome> SelectedVerdict(int prNumber, string sha, string main, string dir, ShellResult result, string covered, ILogger log, CancellationToken ct)
    {
        var failures = FailureSet(result.Output, dir);
        if (await Saturated(prNumber, sha, result, failures.Count > 0, log, ct, over: main) is { } dropped) return dropped;
        if (result.ExitCode == 0)
        {
            var body = HarnessTexts.Fill(ctx.Texts.GateSelectedVerdict, ("word", "green"), ("sha", sha[..8]), ("text", covered))
                + $"{By}\n\n{ctx.Texts.Signature}\n{Markers.Selected(true, sha)}\n{ByMarker(sha)}";
            await Repo.Comment(prNumber, body);
            return new JobOutcome("green, its selected run green");
        }
        if (result.TimedOut && failures.Count == 0) return await OutOfTime(prNumber, sha, result.Output, log, ct, over: main);
        if (await AllMains(failures, main, ct)) return await Waits(prNumber, sha, main, log, ct, over: true);
        var why = ctx.Texts.GateSelectedRed;
        var marker = Markers.GateFailed(sha, main, failures) is { } packed ? $"{packed}\n{Markers.Selected(false, sha)}" : Markers.Selected(false, sha);
        return await Verdict(prNumber, sha, green: false, $"{covered} {why}", Failures(result.Output),
            "red", new JobOutcome("red — its selected run", Failed: true), log, ct, marker: marker, failed: failures, said: DetailOf(ctx.Texts, result.Output, dir), over: main);
    }

    // What a selected run covered, as a verdict says it: each piece it ran and the minutes it took, and
    // each it left to the cut, why, and the minutes its record gives it, a suite's classes by name.
    internal static string Covered(SelectedRun run, HarnessTexts texts, int budget)
    {
        if (run.Ran.Count == 0 && run.Left.Count == 0) return texts.GateSelectedNone;
        var said = new List<string>();
        if (run.Ran.Count > 0)
        {
            var ran = string.Join(", ", run.Ran.Select(r => $"{Piece(r.Piece)} ({Minutes(r.Took)} min)"));
            said.Add(HarnessTexts.Fill(texts.GateSelectedRan, ("minutes", Minutes(TimeSpan.FromTicks(run.Ran.Sum(r => r.Took.Ticks)))), ("ran", ran)));
        }
        else
        {
            said.Add(texts.GateSelectedNoneRan);
        }
        if (run.Left.Count > 0)
        {
            var left = string.Join(", ", run.Left.GroupBy(l => (l.Piece.Name, l.Why)).Select(l => $"{Left([.. l.Select(p => p.Piece)])} ({Timed(l.Key.Why switch
            {
                LeftWhy.Budget => HarnessTexts.Fill(texts.GateLeftBudget, ("minutes", budget)),
                LeftWhy.Whole => texts.GateLeftWhole,
                LeftWhy.NoRecord => texts.GateLeftNoRecord,
                LeftWhy.Machine => HarnessTexts.Fill(texts.GateLeftMachine, ("why", run.Unable.GetValueOrDefault(l.First().Piece) ?? "")),
                _ => texts.GateLeftClock,
            }, l.Sum(p => p.Piece.Seconds))})"));
            said.Add(HarnessTexts.Fill(texts.GateSelectedLeft, ("left", left)));
        }
        return string.Join(' ', said);

        // A piece no record times says no minutes.
        string Timed(string why, double seconds)
        {
            return seconds > 0 ? HarnessTexts.Fill(texts.GateLeftMinutes, ("why", why), ("minutes", Minutes(TimeSpan.FromSeconds(seconds)))) : why;
        }

        static string Left(IReadOnlyList<SelectedPiece> pieces)
        {
            var piece = Piece(pieces[0] with { Classes = pieces.Sum(p => p.Classes) });
            var names = pieces.Select(p => p.Short).OfType<string>().ToList();
            if (names.Count == 0) return piece;
            return $"{piece}: {string.Join(", ", names.Take(NamedMost).Select(n => $"`{n}`"))}{(names.Count > NamedMost ? $" and {names.Count - NamedMost} more" : "")}";
        }

        static string Piece(SelectedPiece p)
        {
            var name = $"`{Path.GetFileNameWithoutExtension(p.Name)}`";
            return p.Classes > 0 ? $"{name} {p.Classes} class(es)" : name;
        }

        static string Minutes(TimeSpan t)
        {
            return t.TotalMinutes.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        }
    }

    // The clock ran out with nothing red: no verdict. The comment says what was green, the head stays ungated and the
    // next pass gates it again; a green this run owed its word to, or a pin's that ran less, is taken back with it.
    // The second in a row at the head holds the story for a hand: no builder can fix a clock, and an analysis has
    // nothing to read in it. With no story to hold, a pin's, it is red by time alone.
    async Task<JobOutcome> OutOfTime(int prNumber, string sha, string output, ILogger log, CancellationToken ct, WholeRun? whole = null, string? over = null)
    {
        var late = HarnessTexts.Fill(ctx.Texts.GateTimedOut, ("minutes", Minutes));
        var green = GreenOf(output, ctx.Texts);
        var thread = await Repo.Thread(prNumber, ct);
        var login = await Repo.Login(ct);
        var lift = Item.Story is { } held ? await ctx.LastLift(held, ct) : null;
        var second = ctx.Markers.LateAt(thread, sha, login, lift);
        if (second && Item.Story is null)
        {
            var red = HarnessTexts.Fill(ctx.Texts.GateOutOfTimeRed, ("late", late), ("green", green));
            return await Verdict(prNumber, sha, green: false, red, null, "a run out of time", new JobOutcome($"red — {late} twice in a row", Failed: true, OutOfTime: true), log, ct, whole: whole, over: over, own: false);
        }
        var (lapse, ended) = await TakenBack(prNumber, sha, [.. ctx.Markers.Bodies(thread, login)], "a run out of time", log, ct, whole, over);
        if (ended is not null) return ended;
        var text = HarnessTexts.Fill(second ? ctx.Texts.GateOutOfTimeAgain : ctx.Texts.GateOutOfTime, ("late", late), ("green", green));
        var body = HarnessTexts.Fill(ctx.Texts.GateVerdict, ("word", ctx.Texts.GateOutOfTimeWord), ("sha", sha[..8]), ("text", text))
            + $"{By}\n\n{ctx.Texts.Signature}{(lapse is null ? "" : $"\n{lapse}")}\n{Markers.GateLate(sha)}\n{ByMarker(sha)}";
        await Repo.Comment(prNumber, body);
        try
        {
            await Repo.SetStatus(sha, Markers.GateContext, "pending", second ? "out of time twice: held for a person" : "out of time: gated again");
        }
        catch (ProviderException e)
        {
            log.LogDebug("no gate status on {Sha}: {Error}", sha[..8], e.Message);
        }
        if (!second || Item.Story is not { } story) return new JobOutcome($"out of time — {late}, gated again", Event: OutOfTimeEvent, OutOfTime: true);
        await ctx.Board.HoldForHand(story, $"{HarnessTexts.Fill(ctx.Texts.GateOutOfTimeTwice, ("pr", prNumber), ("head", sha[..8]), ("minutes", Minutes), ("green", green))} {ctx.Texts.Signature}", ct);
        log.LogWarning("PR #{Pr}: out of time twice in a row at {Sha} — #{Story} held for a hand", prNumber, sha[..8], story);
        return new JobOutcome($"out of time twice in a row — {late}, held for a hand", Event: HeldEvent, Failed: true, OutOfTime: true);
    }

    // What a run that says no verdict does to the one at the head: a green it was owed by (over: the main that
    // green merged), or a pin's that ran less than it, is taken back; any other verdict stands, and drops this run.
    // A pin no longer open is asked nothing more: what follows is PinBumps.RedAfter's.
    async Task<(string? Lapse, JobOutcome? Ended)> TakenBack(int pr, string sha, IReadOnlyList<string> bodies, string word, ILogger log, CancellationToken ct, WholeRun? whole, string? over)
    {
        if (over is not null && Markers.SelectedAt(bodies, sha) is { State: CiState.Pending }) return (Markers.GateLapsed(sha, over), null);
        if (whole is not null && Thin(bodies, sha))
        {
            if (await Repo.Pr(pr, ct) is { Open: false } gone) return (null, await new PinBumps(ctx).RedAfter(gone, sha, new HashSet<string>(), whole, log, ct));
            return (Markers.GateLapsed(sha, whole.Main), null);
        }
        return (null, Dropped(bodies, pr, sha, word, log));
    }

    // The Verify event a gate out of time with nothing red fires, when it asks for its turn again.
    public const string OutOfTimeEvent = "OutOfTime";

    // What a run cut by its clock had finished green: the build, and each test project that passed.
    internal static string GreenOf(string output, HarnessTexts texts)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var suites = lines.Select(l => PassedSuite().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToList();
        if (suites.Count > 0) return HarnessTexts.Fill(texts.GateTestsGreen, ("count", suites.Count), ("names", string.Join(", ", suites)));
        return lines.Any(l => BuildSucceeded().IsMatch(l)) ? texts.GateBuildGreen : texts.GateNothingGreen;
    }

    // The test projects a run started and never finished, in the order they started.
    internal static IReadOnlyList<string> UnfinishedOf(string output)
    {
        var lines = output.Split('\n');
        var ended = lines.Select(l => EndedSuite().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
        return lines.Select(l => StartedSuite().Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().Where(n => !ended.Contains(n)).ToList();
    }

    // Whether a run's output shows anything red: a failed test, a build error, a test project that failed.
    internal static bool AnyRed(string output)
    {
        return output.Split('\n').Any(l => IsFailureLine(l) || FailedSuite().IsMatch(l));
    }

    // A head judged while this run built (another harness's verdict) keeps that verdict: this run's word is
    // dropped, said in the log alone — no comment, no status, no event. Every marker this job writes reads the thread first.
    static JobOutcome? Dropped(IEnumerable<string> bodies, int pr, string sha, string word, ILogger log)
    {
        if (Markers.VerdictAt(bodies, sha) is not { } said) return null;
        log.LogWarning("PR #{Pr}: {Word} at {Sha} dropped — the head already reads {Said}", pr, word, sha[..8], said);
        return new JobOutcome($"{word} dropped — {said.ToString().ToLowerInvariant()} at {sha[..8]} already", Idle: true);
    }

    // A green at the head that no whole run gave (Markers.WholeGreenAt).
    static bool Thin(IEnumerable<string> bodies, string sha)
    {
        return Markers.VerdictAt(bodies, sha) == CiState.Green && !Markers.WholeGreenAt(bodies, sha);
    }

    // Who gave a verdict, in its words and as its marker: the machine and the Harness version it runs.
    string By => $"\n\n{HarnessTexts.Fill(ctx.Texts.GateBy, ("machine", ctx.Options.Machine), ("version", HarnessVersion.Current ?? "unknown"))}";

    string ByMarker(string sha)
    {
        return Markers.GateBy(sha, ctx.Options.Machine, HarnessVersion.Current ?? "unknown");
    }

    // The verdict, unless the head already carries one: then the run's outcome is the drop — but for a whole
    // run's over a green that ran less (Thin): it takes that green's place, and on a PR no longer open lands
    // nothing, a red's tests going to the board (PinBumps.RedAfter). A whole run's tests that are main's own
    // go to the board whatever its color (PinBumps.MainsReds). The verdict of
    // the gate a round's words bought (DevJob.Rerun) is said on the story too: a green names the tests red at
    // the first gate, a red stalls the story with both reds named, and no round is planned on it. So is it on the
    // red that says the PR's rounds do not converge (Unconverged); `own` is false for a red no round is to blame for.
    async Task<JobOutcome> Verdict(int pr, string sha, bool green, string text, string? detail, string word, JobOutcome outcome, ILogger log, CancellationToken ct, string? main = null, string? marker = null, IReadOnlySet<string>? failed = null, string said = "", WholeRun? whole = null, string? over = null, bool own = true)
    {
        var thread = await Repo.Thread(pr, ct);
        var login = await Repo.Login(ct);
        var bodies = ctx.Markers.Bodies(thread, login).ToList();
        string? lapse = null;
        // A selected run's red over the green it was owed by (over: the main that green merged) takes it back.
        if (over is not null && !green && Markers.SelectedAt(bodies, sha) is { State: CiState.Pending })
        {
            lapse = Markers.GateLapsed(sha, over);
        }
        else if (whole is not null && Thin(bodies, sha))
        {
            var now = await Repo.Pr(pr, ct);
            if (!now.Open && !green)
            {
                await MainsReds();
                return await new PinBumps(ctx).RedAfter(now, sha, failed ?? new HashSet<string>(), whole, log, ct);
            }
            if (!now.Open) outcome = new JobOutcome($"pin to {whole.Version} green at {sha[..8]}, its PR no longer open", Idle: true);
            log.LogWarning("PR #{Pr}: the pin's whole run at {Sha} is {Word} over a green that ran less — the whole run's stands", pr, sha[..8], word);
            lapse = Markers.GateLapsed(sha, whole.Main);
        }
        else if (Dropped(bodies, pr, sha, word, log) is { } dropped)
        {
            return dropped;
        }
        var first = Item.Story is not null && Markers.RerunDue(bodies, sha) ? Markers.FailedAt(bodies, sha)?.Failed : null;
        var rerun = first is null ? null : green
            ? HarnessTexts.Fill(ctx.Texts.RerunGreen, ("pr", pr), ("head", sha[..8]), ("tests", Named(first)))
            : HarnessTexts.Fill(ctx.Texts.RerunRed, ("pr", pr), ("head", sha[..8]), ("first", Named(first)), ("second", failed is { Count: > 0 } ? Named(failed) : text));
        if (rerun is not null && green) text = $"{text} {rerun}";
        var body = HarnessTexts.Fill(ctx.Texts.GateVerdict, ("word", green ? "green" : "red"), ("sha", sha[..8]), ("text", text))
            + (detail is null ? "" : $"\n\n```\n{detail}\n```")
            + said
            + $"{By}\n\n{ctx.Texts.Signature}" + (lapse is null ? "" : $"\n{lapse}") + $"\n{Markers.Gate(green, sha, main)}"
            + (marker is null ? "" : $"\n{marker}")
            + (green || !own ? "" : $"\n{Markers.GateOwn(sha)}")
            + $"\n{ByMarker(sha)}";
        await Repo.Comment(pr, body);
        await MainsReds();
        try
        {
            await Repo.SetStatus(sha, Markers.GateContext, green ? "success" : "failure", green ? "build and affected tests green" : "red: see the PR comment");
        }
        catch (ProviderException e)
        {
            // The comment is the verdict; the status is a courtesy the token may not be allowed.
            log.LogDebug("no gate status on {Sha}: {Error}", sha[..8], e.Message);
        }
        if (Item.Story is not { } story) return outcome;
        var stop = green || !own ? null : await Unconverged(story, pr, [.. thread, new PrNote(DateTimeOffset.UtcNow, body, login)], ct);
        if (rerun is not null) log.LogInformation("PR #{Pr}: {Word} at {Sha}, the gate its round's words bought", pr, green ? "green" : "red", sha[..8]);
        if (stop is Stop.Hold)
        {
            var asked = HarnessTexts.Fill(ctx.Texts.GateStillRed, ("pr", pr), ("head", sha[..8]));
            await ctx.Board.HoldForHand(story, $"{(rerun is null ? asked : $"{asked}\n\n{rerun}")} {ctx.Texts.Signature}", ct);
            log.LogWarning("PR #{Pr}: red again at {Sha} after its reds stalled #{Story} — held for a hand", pr, sha[..8], story);
            return outcome with { Summary = $"{outcome.Summary} — its rounds do not converge, held for a hand", Event = HeldEvent };
        }
        if (rerun is null && stop is null) return outcome;
        if (!green) await ctx.Board.AddLabels(story, Labels.Stalled);
        var fourth = stop is null ? null : HarnessTexts.Fill(ctx.Texts.GateFourthRed, ("pr", pr));
        await ctx.Board.Comment(story, $"{string.Join("\n\n", new[] { rerun, fourth }.OfType<string>())} {ctx.Texts.Signature}{(stop is null ? "" : $"\n{Markers.RedsStalled(pr)}")}");
        if (stop is not null) log.LogWarning("PR #{Pr}: own red number {Most} at {Sha} with no green between — #{Story} stalled", pr, ReviewJob.RoundsMost, sha[..8], story);
        return green ? outcome : outcome with { Event = outcome.Event ?? StalledEvent };

        Task MainsReds()
        {
            return whole is { Mains.Count: > 0 } ? new PinBumps(ctx).MainsReds(pr, whole.Mains, whole, log, ct) : Task.CompletedTask;
        }
    }

    // The Verify event a red at the gate a round's words bought fires, and a PR's fourth red of its own.
    public const string StalledEvent = "Stalled";

    // The Verify event the next red of the PR's own after that fourth fires: the story is held for a hand.
    public const string HeldEvent = "Held";

    enum Stop
    {
        Stall,
        Hold,
    }

    // What a red of the PR's own does to its story past the round it owes, on the thread with that red in it:
    // Stall at the reviewer's number of red heads with no green between, Hold at any own red after that stall. Both
    // are counted from a hand's last lift; an analysis that sends the story back gives no rounds anew, as in ReviewJob.
    async Task<Stop?> Unconverged(int story, int pr, IReadOnlyList<PrNote> thread, CancellationToken ct)
    {
        var lift = await ctx.LastLift(story, ct);
        var (heads, green) = ctx.Markers.OwnReds(thread.Where(n => lift is null || n.At > lift), await Repo.Login(ct));
        var since = new[] { lift, green }.Max();
        var board = await ctx.Repo.Login(ct);
        if ((await ctx.Board.Comments(story, ct)).Any(c => (since is null || c.At > since) && ctx.Markers.Says(c, Markers.RedsStalled(pr), board))) return Stop.Hold;
        return heads.Count >= ReviewJob.RoundsMost ? Stop.Stall : null;
    }

    // Failures as a thread names them: each test or build error in code, in order.
    static string Named(IReadOnlySet<string> failed, int most = int.MaxValue)
    {
        return string.Join(", ", failed.Order(StringComparer.Ordinal).Take(most).Select(f => $"`{(IsTest(f) ? f["Failed ".Length..] : f)}`"))
            + (failed.Count > most ? $" and {failed.Count - most} more" : "");
    }

    async Task Broke(int pr, string sha, string error, ILogger log, string? marker = null)
    {
        var body = HarnessTexts.Fill(ctx.Texts.GateVerdict, ("word", "broke"), ("sha", sha[..8]), ("text", HarnessTexts.Fill(ctx.Texts.GateBroke, ("error", error))))
            + $"\n\n{ctx.Texts.Signature}" + (marker is null ? "" : $"\n{marker}");
        try
        {
            await Repo.Comment(pr, body);
        }
        catch (ProviderException e)
        {
            log.LogDebug("no gate-broke comment on {Sha}: {Error}", sha[..8], e.Message);
        }
    }

    async Task<JobOutcome> Waits(int pr, string sha, string main, ILogger log, CancellationToken ct, bool over = false, WholeRun? whole = null)
    {
        var bodies = await Bodies(pr, ct);
        over = over && Markers.SelectedAt(bodies, sha) is { State: CiState.Pending };
        // A pin's whole run takes a narrower green back here too; a PR no longer open waits for nothing.
        if (whole is not null && Thin(bodies, sha))
        {
            if (await Repo.Pr(pr, ct) is { Open: false } gone) return await new PinBumps(ctx).RedAfter(gone, sha, new HashSet<string>(), whole, log, ct);
            over = true;
        }
        if (!over && Dropped(bodies, pr, sha, "red only where main is red", log) is { } dropped) return dropped;
        var body = HarnessTexts.Fill(ctx.Texts.GateVerdict, ("word", "red"), ("sha", sha[..8]), ("text", HarnessTexts.Fill(ctx.Texts.GateWaits, ("main", main[..8]))))
            + $"{By}\n\n{ctx.Texts.Signature}{(over ? $"\n{Markers.GateLapsed(sha, main)}" : "")}\n{Markers.GateWaits(sha, main)}\n{ByMarker(sha)}";
        await Repo.Comment(pr, body);
        try
        {
            await Repo.SetStatus(sha, Markers.GateContext, "pending", $"red only where main is red at {main[..8]}");
        }
        catch (ProviderException e)
        {
            log.LogDebug("no gate status on {Sha}: {Error}", sha[..8], e.Message);
        }
        return new JobOutcome($"red only where main is red at {main[..8]} — gated again once main moves", Idle: true);
    }

    // What failed, comparable across slots and runs: the failed tests by name, else the build errors,
    // with the slot's own path and a test's time taken out.
    internal static IReadOnlySet<string> FailureSet(string output, string dir)
    {
        var root = dir.TrimEnd('/', '\\');
        var lines = output.Split('\n').Select(l => (root.Length == 0 ? l.TrimEnd('\r') : l.TrimEnd('\r').Replace(root, "", StringComparison.Ordinal)).Trim()).ToList();
        var failed = lines.Where(l => FailedTest().IsMatch(l)).Select(l => TestTime().Replace(l, "")).ToHashSet();
        return failed.Count > 0 ? failed : lines.Where(l => BuildError().IsMatch(l)).ToHashSet();
    }

    // A line the failure sets read: kept through the output's cut, since failures come all along a run.
    internal static bool IsFailureLine(string line)
    {
        return FailedTest().IsMatch(line) || BuildError().IsMatch(line);
    }

    // What is read off a run's output, kept through the cut: the failures, what started, what ended and what went green.
    internal static bool IsKeptLine(string line)
    {
        return IsFailureLine(line) || StartedSuite().IsMatch(line) || EndedSuite().IsMatch(line) || FailedSuite().IsMatch(line) || BuildSucceeded().IsMatch(line);
    }

    // What a builder needs to start: the failed test names, else the build errors, else the tail, whose
    // lines are the run's own words: carried as an entry's are (Safe), so none opens a marker.
    internal static string Failures(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        var failed = lines.Where(l => FailedTest().IsMatch(l)).Select(l => l.Trim()).Distinct().Take(30).ToList();
        if (failed.Count > 0) return string.Join('\n', failed);
        var errors = lines.Where(l => BuildError().IsMatch(l)).Select(l => l.Trim()).Distinct().Take(30).ToList();
        if (errors.Count > 0) return string.Join('\n', errors);
        return string.Join('\n', lines.Where(l => l.Length > 0).TakeLast(30).Select(l => Safe(l, "")));
    }

    // A gate that ran out its clock on a saturated machine: its comment is written, the job ends as the machine's (HarnessLoop.Sail).
    internal sealed class MachineSaturated(string message, string reading) : Exception(message)
    {
        public string Reading { get; } = reading;
    }

    [GeneratedRegex(@"^\s*Failed \S")] private static partial Regex FailedTest();
    [GeneratedRegex(@": error [A-Z]+\d+:")] private static partial Regex BuildError();
    [GeneratedRegex(@"\s*\[(?:<\s*)?[\d.,]+ (?:h|m|s|ms)(?: [\d.,]+ (?:h|m|s|ms))*\]$")] private static partial Regex TestTime();
    [GeneratedRegex(@"^\s*Passed!\s+-.*\s-\s+(\S+?)\.dll\b")] private static partial Regex PassedSuite();
    [GeneratedRegex(@"^\s*Test run for (?:.*[/\\])?([^/\\]+)\.dll\b")] private static partial Regex StartedSuite();
    // A project's summary line, or the runner's word that its filter left it no test to run.
    [GeneratedRegex(@"^\s*(?:(?:Passed|Failed|Skipped)!\s+-.*\s-\s+|No test matches the given testcase filter .*[/\\])([^\s/\\]+)\.dll\b")] private static partial Regex EndedSuite();
    [GeneratedRegex(@"^\s*Failed!\s+-")] private static partial Regex FailedSuite();
    [GeneratedRegex(@"^\s*Build succeeded\b")] private static partial Regex BuildSucceeded();
}
