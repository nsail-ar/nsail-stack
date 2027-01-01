// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using NSail.Harness.Agents;
using NSail.Harness.Board;
using NSail.Harness.Builds;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Jobs;

// What every job reads and writes through. One per harness.
public sealed class JobContext(
    IBoard board,
    RepositorySet repos,
    IReadOnlyDictionary<string, Workspace> workspaces,
    IAgent agent,
    HarnessOptions options,
    IEnumerable<ILaneEnvironment> environments,
    ILoggerFactory logs,
    BuildLeases leases)
{
    public IBoard Board { get; } = board;
    public RepositorySet Repos { get; } = repos;
    public IRepository Repo => Repos.Default;

    // The default repository's slots: where every seat starts, the gate builds and a release cuts.
    public Workspace Workspace => workspaces[Repo.Name];
    public IAgent Agent { get; } = OneAccount(agent, options);
    public HarnessOptions Options { get; } = options;
    public HarnessTexts Texts => Options.Texts;
    public StoryNames Names { get; } = options.Names();
    public Markers Markers { get; } = new(options.ReviewMarker, options.MarkerAuthors);

    // Where a story's work reached the default branch: its own merge, or the fix its analysis named.
    public Task<Merge?> LandingOf(int story, CancellationToken ct = default)
    {
        return StoryLanding.Of(Repos, Board, Markers, story, ct);
    }

    // The commits the analysis of a story named as its fix. Kept while nothing touches the story: the version of a
    // release asks it of every open one.
    internal async Task<IReadOnlyList<string>> FixesOf(Issue story, string login, CancellationToken ct = default)
    {
        if (story.TouchedAt is { } touched && _fixes.TryGetValue(story.Number, out var known) && known.Touched == touched) return known.Shas;
        IReadOnlyList<string> shas = Markers.FixOf(await Board.Comments(story.Number, ct), login)?.Shas ?? [];
        if (story.TouchedAt is { } at) _fixes[story.Number] = (at, shas);
        return shas;
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<int, (DateTimeOffset Touched, IReadOnlyList<string> Shas)> _fixes = new();

    public ILoggerFactory Logs { get; } = logs;
    public BuildLeases Leases { get; } = leases;

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _seated = new();

    // The log sources a Watch worker reads, by Name: the host's providers (AddOpenObserve, ...).
    public IReadOnlyList<Watching.ILogSource> LogSources { get; init; } = [];

    // How a Standup worker sends its mail (Harness:Mail).
    public Mailing.IMailSender? Mail { get; init; }

    // The registry a Packages worker prunes: the code host's provider (AddGitHub).
    public Pruning.IContainerPackages? Packages { get; init; }

    // The machine's pressure as the kernel reports it, read where a decision needs it.
    public IPressure Pressure { get; init; } = new ProcPressure();

    // The nodes a build runs at here, its test hosts too: BuildNodes, or what the memory holds of them.
    internal int BuildNodes => Options.Pressure.Width(Options.BuildNodes, Pressure.Read());

    // How often a pin's whole run asks whether its PR was closed unmerged.
    public TimeSpan PinWatch { get; init; } = TimeSpan.FromMinutes(1);

    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (span, ct) => Task.Delay(span, ct);

    // The stories' locks, read where a job asks whether its story is still its own.
    public IStoryLock? Locks { get; init; }

    // The rings the releases are walked on, asked of the Ops that makes them.
    public Rings.IRings? Rings { get; init; }

    // The read doors an Analyze seat asks through (Api.ReadDoors): the host's own, so the API's gate
    // finds the door a job opened.
    public Api.ReadDoors Doors { get; init; } = new();

    // What runs an analyst's reruns, unlocks and cuts: the loop, once it runs.
    public IHarnessVerbs? Verbs { get; set; }

    readonly System.Collections.Concurrent.ConcurrentDictionary<WorkItem, byte> _lost = new();

    // Whether the item's job lost its lock while it ran (HarnessLoop.KeepLocks): its story or its cut is
    // another harness's now, and the job writes nothing more to the board or the code host.
    // A job run inside another (Within) loses with it.
    public bool Lost(WorkItem item)
    {
        return _lost.ContainsKey(item) || _within.TryGetValue(item, out var outer) && Lost(outer);
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<WorkItem, WorkItem> _within = new();

    // A job run as a step of another, in its slot and under its story lock and its one build turn: what
    // builds there queues for no turn of its own (LaneEnv). Minutes, when given, is the most the step may take.
    internal IDisposable Within(WorkItem item, WorkItem outer, int? minutes = null)
    {
        _within[item] = outer;
        Pin(item);
        if (minutes is { } most && _pinned.TryGetValue(item, out var worker) && StepOf(item).Minutes > most)
        {
            var shorter = worker.Copy();
            shorter.Minutes = most;
            _pinned[item] = shorter;
        }
        return new Step(() =>
        {
            Forget(item);
            _within.TryRemove(item, out _);
        });
    }

    // The builders running as a step of another job, which the loop's running jobs do not show.
    internal int BuildersWithin => _within.Keys.Count(i => i.Kind == WorkKind.Dev);

    sealed class Step(Action ended) : IDisposable
    {
        public void Dispose()
        {
            ended();
        }
    }

    // The first enabled worker, by Priority then name, that runs this kind of job: whom a step is run as.
    internal string? WorkerOf(WorkKind kind)
    {
        return Options.Workers.Where(w => w.Value.Enabled && WorkerTypes.All.TryGetValue(w.Value.Type, out var type) && type.Kind == kind
                && !(kind == WorkKind.Gate && string.Equals(w.Value.Target, "main", StringComparison.OrdinalIgnoreCase)))
            .OrderBy(w => w.Value.Priority).ThenBy(w => w.Key, StringComparer.Ordinal).Select(w => w.Key).FirstOrDefault();
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<WorkItem, int> _taken = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<WorkItem, int> _taking = new();

    // What takes a story's lock for a job already running: the loop, once it runs.
    internal Func<WorkItem, int, Task<bool>>? Acquire { get; set; }

    // The story whose lock the item's job took while it ran (Take): the loop renews and releases it with
    // the job's own.
    public int? Taken(WorkItem item)
    {
        return _taken.TryGetValue(item, out var story) ? story : null;
    }

    // Whether the item's job holds the story's lock, or is taking it: no sweep releases it.
    internal bool Holds(WorkItem item, int story)
    {
        return item.Story == story && !Freed(item) || Taken(item) == story || _taking.TryGetValue(item, out var taking) && taking == story;
    }

    // The lock of a story the job filed or found while it ran; false when another job holds it.
    public async Task<bool> Take(WorkItem item, int story)
    {
        if (item.Story == story || Taken(item) == story) return true;
        _taking[item] = story;
        try
        {
            if (Acquire is not null && !await Acquire(item, story)) return false;
            // Kept only once acquired: the renewal beat would read one not taken yet as lost.
            _taken[item] = story;
            return true;
        }
        finally
        {
            _taking.TryRemove(item, out _);
        }
    }

    internal void Lose(WorkItem item)
    {
        _lost.TryAdd(item, 0);
    }

    internal void Forget(WorkItem item)
    {
        _lost.TryRemove(item, out _);
        _freed.TryRemove(item, out _);
        _announced.TryRemove(item, out _);
        _pinned.TryRemove(item, out _);
        _taken.TryRemove(item, out _);
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<WorkItem, WorkerOptions> _pinned = new();

    // The worker's settings as they stand at the job's start, which are the job's to its end whatever
    // Ops changes meanwhile (OpsSettings).
    internal void Pin(WorkItem item)
    {
        if (item.Worker is { } name && Options.Workers.TryGetValue(name, out var worker)) _pinned[item] = worker;
    }

    // Slots enough for that many lanes, in every repository.
    internal void Grow(int lanes)
    {
        foreach (var w in workspaces.Values) w.Grow(lanes);
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<WorkItem, HashSet<string>> _announced = new();

    // The holds the item's job said it lifts and that have not come off yet.
    internal ICollection<string> Announced(WorkItem item)
    {
        return _announced.GetOrAdd(item, _ => []);
    }

    // A job's comment with the marker of each hold its ending is about to lift (Lifts): those the story wears
    // and every one of these events takes off, by the worker's actions or its type's.
    public async Task<string> Lifting(WorkItem item, int story, string body, CancellationToken ct, params string[] events)
    {
        if (events.Length == 0) return body;
        var step = StepOf(item);
        var on = Worker.ActionsOf(WorkerTypes.All[step.Worker.Type], step.Worker);
        var off = Labels.Lifts.Where(l => events.All(e => JobEvents.Actions(on, new JobOutcome("", Event: e))
            .Any(a => a.Action.RemoveLabel is { } remove && ActionOptions.Names(remove).Contains(l)))).ToList();
        if (off.Count == 0) return body;
        var worn = await Board.Labels(story, ct);
        off.RemoveAll(l => !worn.Contains(l));
        if (off.Count == 0) return body;
        foreach (var label in off) Announced(item).Add(label);
        return $"{body.TrimEnd()}\n\n{string.Join('\n', off.Select(Markers.Lifting))}";
    }

    // The last time a hand lifted a hold of the story (Lifts).
    public async Task<DateTimeOffset?> LastLift(int story, CancellationToken ct = default)
    {
        return await Board.LastLift(story, Markers, await Repo.Login(ct), ct);
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<WorkItem, byte> _freed = new();

    // Whether the item's job let its story go while it ran (a gate past its verdict, running its selected
    // run beside the review): the story's lock is no longer its own, and the loop neither renews nor
    // releases it, nor puts the story back on a break.
    public bool Freed(WorkItem item)
    {
        return _freed.ContainsKey(item);
    }

    // What lets a running job's story lock go: the loop, once it runs. Without it the job keeps it.
    internal Func<WorkItem, Task<bool>>? Release { get; set; }

    // The job's story lock let go, so a review can take the story while the job goes on; false when
    // it could not be, and the job keeps it.
    public async Task<bool> LetGo(WorkItem item)
    {
        // Freed before the release: the renewal beat must not read the lock as lost meanwhile.
        _freed.TryAdd(item, 0);
        if (Release is not null && await Release(item)) return true;
        _freed.TryRemove(item, out _);
        return false;
    }

    // How the default repository builds and tests, when it says (Repositories[].Build).
    public IBuilder? Builder
    {
        get => field ??= Builders.For(Options.DefaultRepository.Build, () => BuildNodes);
        init;
    }

    // How a repository builds and tests, when its Build says.
    public IBuilder? BuilderOf(IRepository repository)
    {
        return Repos.IsDefault(repository.Name) ? Builder : Builders.For(Repos.OptionsOf(repository).Build, () => BuildNodes);
    }

    // What a job runs: its worker's seat (with the worker's prompt layered after the seat's), command,
    // minutes (its type's when unset) and variables.
    public JobStep StepOf(WorkItem item)
    {
        if (item.Worker is not { } name || !(_pinned.TryGetValue(item, out var w) || Options.Workers.TryGetValue(name, out w))) throw new InvalidOperationException($"{item} names no worker");
        var agent = w.Seat is { } seat ? Options.Seats[seat].Clone() : null;
        if (agent is not null)
        {
            agent.WorkerPrompt = w.Prompt;
            agent.WorkerPromptFile = w.PromptFile;
        }
        var command = w.Command is { } run ? new CommandOptions { Run = run, Args = w.Args } : null;
        return new JobStep(w, agent, command, w.Minutes ?? WorkerTypes.All[w.Type].Minutes, w.Variables);
    }

    // One of a job's events fired while it runs, not at its end (a builder's start, a voyage that ends
    // with no PR): the worker's actions for it, or its type's. The board moves only where an action says
    // so; a move the board refuses is logged, not thrown.
    public async Task Fire(WorkItem item, string evt, int story, ILogger log, CancellationToken ct)
    {
        var step = StepOf(item);
        if (!Worker.ActionsOf(WorkerTypes.All[step.Worker.Type], step.Worker).TryGetValue(evt, out var actions)) return;
        var signature = step.Agent is { Signature.Length: > 0 } seat ? seat.Signature : Texts.Signature;
        foreach (var a in actions)
        {
            if (a.MoveTo is { } stage) await Board.TrySetStage(story, stage, log, ct);
            else await JobEvents.Apply(Board, story, evt, a, signature, null, Announced(item), Texts, ct);
        }
    }

    // A seat's run, and the end of its reach: every clone it shared is rewritten as the harness wrote it
    // before any other git runs there. A restore that fails costs nothing here: the next Prepare redoes it,
    // and the work the seat left is still to be delivered. One its API answered ends the outage its story was told of.
    public async Task<AgentResult> RunSeat(AgentRun run, CancellationToken ct, int? story = null)
    {
        try
        {
            var result = await Agent.Run(run, ct);
            // Marked once the agent ran: a seat that could not be equipped spent none.
            _seated[run.LogPath] = 0;
            if (story is { } n && result is { ApiFailure: null, QuotaRefused: false }) await PastProvider(n, ct);
            return result;
        }
        finally
        {
            await Restore();
        }
    }

    // The clones as the harness wrote them, after anything that ran a branch's code as the seats' account in a
    // slot (a seat, the guards a builder's commits are judged by): what it planted there is gone before the
    // harness runs git in them again.
    internal async Task Restore()
    {
        foreach (var w in workspaces.Values)
        {
            try
            {
                await w.Restore();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
            }
        }
    }

    // A step's agent counts for the job it ran in.
    internal void Seated(string step, string logPath)
    {
        if (TookSeat(step)) _seated[logPath] = 0;
    }

    // Whether the job that writes this log ran an agent; asked once, when the job ends.
    public bool TookSeat(string logPath)
    {
        return _seated.TryRemove(logPath, out _);
    }

    // A slot's build outputs belong to whoever built them, and a build sets the time of a file only if it owns it: the seats
    // and the steps that run code share the slots, so they share the account, or have none.
    static IAgent OneAccount(IAgent agent, HarnessOptions options)
    {
        if (agent.RunsAs != options.RunCodeAs)
        {
            throw new InvalidOperationException(
                $"The seats run as {agent.RunsAs ?? "the harness user"} and Harness:RunCodeAs is {options.RunCodeAs ?? "unset"}: two accounts building in one slot cannot keep each other's outputs. Name the same account in both, or in neither");
        }
        return agent;
    }

    // What a seat or a step that runs code wrote in is removed through their account. A folder that account
    // cannot remove is the machine's fault, not the story's: every job on the slot would meet it.
    public async Task Remove(string dir, CancellationToken ct = default)
    {
        try
        {
            await Shell.Remove(dir, Options.RunCodeAs, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new WorkspaceFault($"reset {Path.GetFileName(dir)}", e);
        }
    }

    // The repository a PR's item works in: the one it names, else the default.
    public IRepository RepoOf(WorkItem item)
    {
        return item.PrRepo is { } name ? Repos.Of(name) : Repo;
    }

    // When the story's branches moved, read where it is built (RepositorySet.RoutedBy): a routed story's
    // branch lives in the repository its label names, and the default one never sees its pushes.
    public async Task<IReadOnlyList<DateTimeOffset>> PushTimes(int story, CancellationToken ct = default)
    {
        var repository = await Repos.RoutedBy(story, await Board.Labels(story, ct), ct);
        return await repository.PushTimes(story, ct);
    }

    // A job's ending on the provider, said on the story with its marker. The agent's API failing is said once until a
    // seat of the story gets past it (PastProvider), whichever seat meets it and however it fails. False, with nothing
    // said, for the second push that did not reach the remote or seat that left no result in a row with no branch of
    // the story moved between them: that one is the story's own, counted as it is without the provider. Both are read
    // from the thread, so they hold across machines.
    public async Task<bool> ProviderEnded(int story, string kind, string text, CancellationToken ct = default)
    {
        var thread = await Board.Comments(story, ct);
        var login = await Repo.Login(ct);
        if (kind == Markers.FailedApi)
        {
            if (Markers.OutageOf(thread, login) is not null) return true;
        }
        else if (Markers.ProviderEndedLast(thread, login) is { } last && last.Kind == kind && !(await PushTimes(story, ct)).Any(p => p > last.Said.At))
        {
            return false;
        }
        await Board.Comment(story, $"{text} {Texts.Signature}\n{Markers.ProviderEnded(kind)}\n{Markers.Uncounted}");
        return true;
    }

    // A seat of the story its API answered: the comment that told of the outage is marked, so the next one is said
    // anew. A board that refuses the mark costs the next outage its comment, never the seat's work.
    async Task PastProvider(int story, CancellationToken ct)
    {
        try
        {
            if (Markers.OutageOf(await Board.Comments(story, ct), await Repo.Login(ct)) is { } said) await Board.Amend(story, said, $"{said.Body.TrimEnd()}\n{Markers.ProviderBack}", ct);
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException)
        {
            Logs.CreateLogger<JobContext>().LogWarning("#{Story}: the provider answers again, and the comment that told of its outage could not be marked: {Error}", story, e.Message);
        }
    }

    // A logger's word for a PR's repository: nothing for the default one, ` {name}` for another, so its
    // lines are told apart wherever the logs are read.
    internal string Where(IRepository repository)
    {
        return Repos.IsDefault(repository.Name) ? "" : $" {repository.Name.Split('/')[^1]}";
    }

    // A repository's own slots: a story it holds is built and pushed there.
    public Workspace WorkspaceOf(IRepository repository)
    {
        return workspaces[repository.Name];
    }

    // The name a job's build turns are held under, so they all come back when the job ends.
    public static string HolderOf(WorkItem item)
    {
        return $"{item.Kind.ToString().ToLowerInvariant()}-{item.Story?.ToString(CultureInfo.InvariantCulture) ?? item.Product ?? (item.Kind == WorkKind.Main ? "head" : item.Kind is WorkKind.Watch or WorkKind.Standup or WorkKind.Packages ? item.Worker ?? "watch" : "drain")}";
    }

    public string LogPath(WorkItem item, DateTimeOffset at)
    {
        var name = $"{at:yyyyMMdd-HHmmss}-{HolderOf(item)}.log";
        var dir = Path.Combine(Options.WorkRoot, "logs");
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, name);
    }

    // The environment every lane's tools see: the providers' credentials (a step that runs code, only if it declares them), the harness's build-turn
    // door, the clock, the node Playwright drives through (PlaywrightNode), and the project's variables (HarnessOptions.Variables, then the worker's own).
    public async Task<Dictionary<string, string>> LaneEnv(DateTimeOffset axe, WorkItem item, JobStep? step = null, CancellationToken ct = default, bool runsCode = false)
    {
        var shims = Path.Combine(AppContext.BaseDirectory, "shims");
        var env = await Variables(step, ct);
        env["PATH"] = shims + Path.PathSeparator + Environment.GetEnvironmentVariable("PATH");
        // The doorman first on the PATH: build-heavy commands wait for a turn (shims/).
        env["HARNESS_URL"] = Options.PublicUrl;
        env["HARNESS_LEASE_TOKEN"] = Options.Control.ResolveLeaseToken();
        env["HARNESS_HOLDER"] = HolderOf(_within.GetValueOrDefault(item, item));
        // The turn is the outer job's, held through its steps.
        if (_within.ContainsKey(item)) env["HARNESS_LEASE_HELD"] = "1";
        env["HARNESS_BUILD_NODES"] = BuildNodes.ToString(CultureInfo.InvariantCulture);
        env["HARNESS_RANK"] = Planner.Rank(item.Tier).ToString(CultureInfo.InvariantCulture);
        // The compiler server and MSBuild nodes outlive a build by design and hold gigabytes: a lane
        // that builds a few times an hour is better off paying the startup than keeping them.
        env["UseSharedCompilation"] = "false";
        env["MSBUILDDISABLENODEREUSE"] = "1";
        // What every CI sets, and what tests read to widen their waits for a busy machine.
        env["CI"] = "true";
        env["VOYAGE_AXE"] = axe.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        env["DOTNET_NOLOGO"] = "1";
        await PlaywrightNode.Lend(env, Logs.CreateLogger(typeof(PlaywrightNode).FullName!), ct);
        // A step that runs a PR's or a branch's code holds a credential only where its Variables name one (GH_TOKEN).
        var credentials = !runsCode || step?.Variables.ContainsKey("GH_TOKEN") == true;
        foreach (var e in environments) e.Lane(env, credentials);
        return env;
    }

    // The project's variables (HarnessOptions.Variables, then the step's own) with their references resolved.
    public Task<Dictionary<string, string>> Variables(JobStep? step, CancellationToken ct = default)
    {
        return VariableReferences.Resolve(Options.Variables.Concat(step?.Variables ?? new Dictionary<string, string>()), RepositoryVariable, ct);
    }

    // The host's own configuration by key (`Telemetry:Authorization`), for a value that hands the
    // machine's setting on (an image built with what its builder runs with). None: nothing resolves.
    public Func<string, string?>? Configured { get; init; }

    // One configured value with its references resolved: `${config:KEY}` the host's configuration,
    // then VariableReferences'. Null when one of them resolves to nothing.
    public Task<string?> Resolve(string value, CancellationToken ct = default)
    {
        var text = value;
        foreach (var m in ConfigReference.Matches(value).Reverse())
        {
            if (Configured?.Invoke(m.Groups[1].Value) is not { Length: > 0 } configured) return Task.FromResult<string?>(null);
            text = text[..m.Index] + configured + text[(m.Index + m.Length)..];
        }
        return VariableReferences.Resolve(text, RepositoryVariable, ct);
    }

    static readonly System.Text.RegularExpressions.Regex ConfigReference = new(@"\$\{config:([^}]+)\}", System.Text.RegularExpressions.RegexOptions.Compiled);

    // A variable the default repository holds; nothing when the token may not read it.
    async Task<string?> RepositoryVariable(string name, CancellationToken ct)
    {
        try
        {
            return await Repo.Variable(name, ct);
        }
        catch (ProviderException)
        {
            return null;
        }
    }

    // A seat's environment: the lane's, without any credential a provider gave it.
    public Dictionary<string, string> SeatEnv(Dictionary<string, string> lane)
    {
        var env = new Dictionary<string, string>(lane);
        foreach (var e in environments) e.Seat(env);
        return env;
    }

    // A slot's checkouts, the default repository's first: a seat's suite builds in whichever its story lives in.
    public IEnumerable<string> SlotDirs(int slot)
    {
        return Repos.All.Select(r => workspaces[r.Name].SlotPath(slot));
    }

    // The environment a builder's seat gets, as its first Develop worker would give it, for what runs as it
    // outside a job (BrowserCheck).
    public async Task<IDictionary<string, string>> BuilderEnv(CancellationToken ct = default)
    {
        var dev = Options.Workers.FirstOrDefault(w => w.Value.Enabled && WorkerTypes.All.TryGetValue(w.Value.Type, out var t) && t.Kind == WorkKind.Dev).Key;
        var item = new WorkItem(WorkKind.Dev, null, null, "check", "browser check", Worker: dev);
        var step = dev is null ? null : StepOf(item);
        return SeatEnv(await LaneEnv(DateTimeOffset.UtcNow + BrowserCheck.Timeout, item, step, ct));
    }

    // A configured command in a checkout, with the step's arguments after its own; one that runs a
    // PR's or a branch's code starts as HarnessOptions.RunCodeAs.
    public Task<ShellResult> Run(CommandOptions command, IEnumerable<string> args, string dir, IDictionary<string, string> env, TimeSpan timeout, TextWriter log, CancellationToken ct = default, Func<string, bool>? keep = null, bool runsCode = false)
    {
        return Commands.Run(command, args, Options, dir, CommandEnv(dir, env), timeout, log, ct, lowPriority: true, keep: keep, runAs: runsCode ? Options.RunCodeAs : null);
    }

    // A command's environment: its checkout as HARNESS_WORKSPACE, and whatever names the providers'
    // own CI gives it.
    Dictionary<string, string> CommandEnv(string dir, IDictionary<string, string> env)
    {
        var here = new Dictionary<string, string>(env);
        here.TryAdd("HARNESS_WORKSPACE", dir);
        foreach (var e in environments) e.Command(here);
        return here;
    }

    // The project's preparation commands, run in a fresh checkout before a seat starts there. One that
    // fails is the machine's fault: the seat would start without what it prepares, on every story.
    // A seat writes the branch, so a relative `.sh`/`.ps1` command is read from `scriptsFrom` (main's checkout)
    // when given (any other program runs as it is and reads the branch), and none runs with the harness's
    // credential or as the harness user: a branch's files must not steer what holds more than the seat does.
    public async Task Prepare(string dir, IDictionary<string, string> env, TextWriter log, CancellationToken ct = default, string? scriptsFrom = null)
    {
        var here = CommandEnv(dir, env);
        here.Remove("GH_TOKEN");
        foreach (var configured in Options.Prepare)
        {
            var command = scriptsFrom is null || Path.IsPathRooted(configured.Run) || Path.GetExtension(configured.Run).ToLowerInvariant() is not (".sh" or ".ps1")
                ? configured
                : new CommandOptions { Run = Path.Combine(scriptsFrom, configured.Run), Args = configured.Args };
            var prepared = await Commands.Run(command, [], Options, dir, here, TimeSpan.FromMinutes(10), log, ct, runAs: Options.RunCodeAs);
            if (prepared.Failure() is { } failure)
            {
                await log.WriteLineAsync($"prepare {command} failed ({failure})");
                throw new WorkspaceFault($"prepare {command}", new InvalidOperationException(failure));
            }
        }
    }

    // The model a story runs on: its `{driver}:{model}` label for this agent, else the seat's own.
    public string ModelOf(IReadOnlySet<string> labels, AgentOptions seat)
    {
        return ModelOf(labels, Agent.Driver, seat.Model);
    }

    internal static string ModelOf(IReadOnlySet<string> labels, string driver, string fallback)
    {
        var prefix = driver + ":";
        var label = labels.FirstOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        return label is null ? fallback : label[prefix.Length..];
    }

    // A seat's words stamped with its signature by the harness when the text lacks it: the dossier
    // fences a reading seat's post by that signature, so it cannot hang on what the seat typed.
    public static string Stamped(string text, AgentOptions seat)
    {
        return seat.Signature.Length == 0 || text.Contains(seat.Signature, StringComparison.Ordinal) ? text : Signed(text, seat);
    }

    // A seat's words, signed as it.
    public static string Signed(string text, AgentOptions seat)
    {
        return $"{text.TrimEnd()}\n\n{seat.Signature}";
    }
}
