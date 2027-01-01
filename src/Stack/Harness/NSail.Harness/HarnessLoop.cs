// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Options;
using NSail.Harness.Api;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;
using NSail.Problems;

namespace NSail.Harness;

// Reads the board, plans, and starts what fits on this machine. A finished job wakes the next
// pass; with nothing running and nothing to take, the board is read on a short poll. In Debug
// it only plans and starts nothing (the start's Setup and browser check still run).
public sealed class HarnessLoop(
    SnapshotReader reader,
    IBoard board,
    IStoryLock locks,
    Workspace workspace,
    JobHistory history,
    JobStats stats,
    JobContext jobs,
    BuildLeases leases,
    LoadSamples load,
    IOptions<HarnessOptions> options,
    IHostApplicationLifetime lifetime,
    HarnessMetrics metrics,
    Watching.WatchState watches,
    HarnessState state,
    ILogger<HarnessLoop> log) : BackgroundService, IHarnessVerbs
{
    // A job that found nothing to do (a story closed, held, already landed) is not sent again
    // for a while: the next pass would plan it again, and the loop would read the board every
    // few seconds for nothing.
    static readonly TimeSpan Backoff = TimeSpan.FromMinutes(10);

    // The longest a provider's rate-limit wait holds the next pass.
    internal static readonly TimeSpan MaxLimitBackoff = TimeSpan.FromMinutes(10);

    // The least a limit holds a pass or a job's item: a `Retry-After` already past, or a reset the machine's
    // clock reads as gone, asks for nothing, and the next call would go out at once and be refused the same way.
    internal static readonly TimeSpan MinLimitBackoff = TimeSpan.FromMinutes(1);

    // A job's result when it ended on the provider's limit or its server's failure, not on its own.
    public const string ProviderResult = "provider";

    // A job's result when a step every job shares failed: the harness's fault, neither the story's nor the crew's.
    public const string SharedResult = "shared";

    // The shared step a refused write of the work root's own files names (jobs.json at a job's start).
    public const string WorkRootWrite = "the work root's write";

    // A job's result when the host's stop cancelled it: neither its break nor the provider's.
    public const string StoppedResult = "stopped";

    // A job's result when this machine's workspace could not be prepared, or a gate ran out its clock while
    // the machine was saturated: the machine's fault, not the story's.
    public const string MachineResult = "machine";

    readonly SemaphoreSlim _wake = new(0);
    readonly Lock _gate = new();
    readonly string _instance = Guid.NewGuid().ToString("N")[..8];
    // Stories whose lock is being taken or whose job is not yet registered in _running.
    readonly ConcurrentDictionary<int, string> _starting = new();
    readonly ConcurrentDictionary<string, RunningJob> _running = new();
    readonly ConcurrentDictionary<string, Task> _sailing = new();
    readonly ConcurrentDictionary<string, DateTimeOffset> _backoff = new();

    // When each item still to start was first planned, and how long each running job waited for it.
    readonly ConcurrentDictionary<string, DateTimeOffset> _planned = new();
    readonly ConcurrentDictionary<string, TimeSpan> _waited = new();
    volatile int _stalled;

    // When this machine last walked each story: a walk that left it where a walk takes it (a walk that
    // could not be done) is not walked again before the next cut. An ending that walked nothing sets no clock
    // (QaJob.WaitsForTheCut). A walk that could not be made is tried
    // again after QaJob.DoubtRecheck instead, or at the hold its doubt names (JobOutcome.HeldUntil, which a
    // doubt on the board sets on every harness). A walk that started and ended NotLive waits that long too,
    // unless a pass reads the tenants on builds that hold it back (LiveBuilds): the plan holds it from then on,
    // and plans it the pass they run it. All start from what this machine's record says (QaJob.Remembered),
    // so a restart walks nothing twice. The last two hold only the walk, not the story's other work, and go
    // once the board shows the story out of the walks (a hand moved it, or put a hold on it, which it lifts
    // to have it walked): the board's doubts are the hold every harness reads.
    readonly ConcurrentDictionary<int, DateTimeOffset> _walked = new(QaJob.Remembered(history.Jobs()).Walked);
    readonly ConcurrentDictionary<int, DateTimeOffset> _walkAgain = new(QaJob.Remembered(history.Jobs()).Again);
    readonly ConcurrentDictionary<int, DateTimeOffset> _notLive = new(QaJob.Remembered(history.Jobs()).NotLive);
    // The walked stories a pass read wearing `unwalkable` (Unwalked); the pass alone touches it.
    readonly HashSet<int> _unwalkable = [];

    internal LiveBuilds Tenants { get; init; } = new(jobs, history);

    // By `worker#story`: a worker's ending that moved nothing where its type would have (a worker a
    // hand moves the board for) left the story where that worker takes it; it is not taken again until
    // somebody touches the story after (a comment, a label, a move). Kept across restarts (HarnessState).
    readonly ConcurrentDictionary<string, DateTimeOffset> _settled = new(state.Settled);

    // The board's clock against this machine's: a touch this close after the ending is the ending's own actions.
    internal static readonly TimeSpan SettleSkew = TimeSpan.FromMinutes(1);
    readonly CancellationTokenSource _jobsStop = new();
    // Each running job's own stop, linked to the host's, and the jobs a hand stopped with who, when and why.
    readonly ConcurrentDictionary<string, CancellationTokenSource> _stops = new();
    readonly ConcurrentDictionary<string, HandStop> _handStopped = new();
    Pass? _last;
    string? _paused = state.Paused;
    DateTimeOffset? _quotaUntil = state.QuotaUntil;
    // Until when a limited pass or a job's limited ending holds every pass; under _gate, as a job ends on its own task.
    DateTimeOffset? _limitedUntil;
    volatile bool _restarting;
    // The cuts whose lock a start is taking: the sweep must not read one as dead before its job runs.
    readonly ConcurrentDictionary<string, string> _cutting = new();
    // Held while a job is marked as having lost its lock or taken off _running: no mark outlives its job.
    readonly Lock _losing = new();
    Task _keeping = Task.CompletedTask;
    // The pause a restart holds while it drains; under _gate.
    string? _restartReason;
    // A restart's drain: the latest moment a job running when it was asked may still end at, and a
    // hand's bound past which what runs is cut.
    DateTimeOffset? _drainBy;
    DateTimeOffset? _cutAt;
    DateTimeOffset? _pausedSince = state.PausedSince;
    bool _orphansSaid;
    bool _restartPause;
    // The pause a failed shared step set: no hand's, so a pass that finds the step passing lifts it. Not kept across a restart.
    bool _sharedPause;
    Func<Task>? _sharedProbe;
    volatile IReadOnlyList<Worker> _workers = Worker.Compile(options.Value);

    // Every worker enabled since the start, as last compiled: a job outlives its worker being turned off,
    // and its ending, its build turn and the gates it holds back still read it (Known).
    readonly ConcurrentDictionary<string, Worker> _everEnabled = new();

    // Each slot's browser check: a slot whose Chromium does not launch gets no build round (Place).
    public BrowserCheck Browsers { get; } = new(slot => [.. jobs.SlotDirs(slot)], ct => jobs.BuilderEnv(ct), () => jobs.Agent.RunsAs, log);

    volatile string? _labelsFailing;

    // The labels the board lacked at this start and the harness could not create, or that it could not read them; null when it holds them all.
    public string? LabelsFailing => _labelsFailing;

    // Workers that take no job for their Setup: it failed, or it has not ended yet (true).
    readonly ConcurrentDictionary<string, bool> _unready = new();

    // The Setup commands that ran well, and the turn to run one.
    readonly HashSet<string> _setUp = [];
    readonly SemaphoreSlim _settingUp = new(1);
    readonly CancellationTokenSource _setupStop = new();
    Task _lateSetup = Task.CompletedTask;
    readonly Lock _reconfiguring = new();
    static readonly TimeSpan SetupTimeout = TimeSpan.FromMinutes(15);

    public Pass? Last
    {
        get { lock (_gate) return _last; }
    }

    // The last value Ops set it to that this Harness took; under _gate.
    bool? _opsTakeNew = options.Value.Ops.TakeSettings ? options.Value.TakeNewFromOps : state.OpsTakeNew;

    // What a hand last set it to and when, until Ops sets it later; under _gate.
    bool? _handTakeNew = YieldsToOps(options.Value, state.OpsTakeNew, state.TakeNewAt) ? null : state.TakeNew ?? (state.TakeNewAt is null ? null : options.Value.TakeNew);
    DateTimeOffset? _handTakeNewAt = state.TakeNewAt;

    // Off, only what is already started moves: rounds, gates, reviews, QA, releases. A hand flips it
    // (POST /new); the settings say where it stands with no flip.
    public bool TakeNew
    {
        get
        {
            lock (_gate) return _handTakeNew ?? options.Value.TakeNew;
        }
        set
        {
            SetTakeNew(value, DateTimeOffset.UtcNow);
        }
    }

    // The switch, and whether a hand's act is what holds it.
    public (bool Value, bool ByHand) TakeNewStands
    {
        get
        {
            lock (_gate) return (_handTakeNew ?? options.Value.TakeNew, _handTakeNew is not null);
        }
    }

    public void SetTakeNew(bool take, DateTimeOffset at, string by = "a hand")
    {
        bool was;
        lock (_gate)
        {
            was = _handTakeNew ?? options.Value.TakeNew;
            (_handTakeNew, _handTakeNewAt) = (take, at);
            Persist();
        }
        log.LogInformation("setting {Setting}: {Old} → {New} ({Owner})", nameof(HarnessOptions.TakeNew), was ? "true" : "false", take ? "true" : "false", by);
        Wake();
    }

    // Under _gate. The hand's value as a restart keeps it: none where it is the machine's own with nothing
    // of Ops' under it, so the file goes on deciding.
    bool? Flip()
    {
        return _handTakeNew == options.Value.TakeNew && _opsTakeNew is null ? null : _handTakeNew;
    }

    // Whether Ops' last word is later than the hand's: by its time, or with none by a value not taken before.
    static bool YieldsToOps(HarnessOptions o, bool? taken, DateTimeOffset? hand)
    {
        if (o.TakeNewSetAt is { } set && hand is { } at) return set > at;
        return o.TakeNewFromOps is { } sent && sent != taken;
    }

    // Under _gate. A machine that refuses Ops' settings for now keeps what it last took, so the same
    // value taken again later is no new act.
    void TakeOpsTakeNew(HarnessOptions o)
    {
        if (!o.Ops.TakeSettings) return;
        if (YieldsToOps(o, _opsTakeNew, _handTakeNewAt)) (_handTakeNew, _handTakeNewAt) = (null, null);
        _opsTakeNew = o.TakeNewFromOps;
    }

    bool SharedPaused
    {
        get
        {
            lock (_gate)
            {
                return _sharedPause;
            }
        }
    }

    public string? Paused
    {
        get
        {
            lock (_gate)
            {
                return _paused;
            }
        }
    }

    // What runs, each with what it is doing now and when its log last moved (JobActivity).
    public IReadOnlyCollection<RunningJob> Running => _running.Values.Select(Activity).ToList();

    RunningJob Activity(RunningJob job)
    {
        JobStep? step;
        try
        {
            step = jobs.StepOf(job.Item);
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException)
        {
            step = null;
        }
        return JobActivity.Read(job, step, jobs.Agent.LongestCommand, leases.Waits(JobContext.HolderOf(job.Item)));
    }

    internal DateTimeOffset? LimitedUntil
    {
        get { lock (_gate) return _limitedUntil; }
    }

    // The stories labelled stalled on the last board read.
    public int Stalled => _stalled;

    // Until when the agent's account refused work (its quota wall): no agent starts before it.
    public DateTimeOffset? AgentsOffUntil
    {
        get { lock (_gate) return _quotaUntil is { } q && q > DateTimeOffset.UtcNow ? q : null; }
    }

    public void Wake()
    {
        _wake.Release();
    }

    public void Pause(string why)
    {
        Pause(why, PauseKind.Hand);
    }

    void Pause(string why, PauseKind by)
    {
        lock (_gate)
        {
            _paused = why;
            _pausedByOps = by == PauseKind.Ops;
            _pausedSince ??= DateTimeOffset.UtcNow;
            _restartPause = false;
            _sharedPause = false;
            Persist();
        }
        log.LogWarning("paused ({Kind}): {Why}", by, why);
    }

    // Whether the pause holding is Ops'; under _gate.
    bool _pausedByOps = state.PausedByOps;

    // The last act of Ops this Harness took, kept across restarts; under _gate.
    string? _opsAct = state.OpsAct;

    public string? PausedBy
    {
        get
        {
            lock (_gate)
            {
                return _paused is null ? null : _pausedByOps ? HarnessStatus.PausedByOps : HarnessStatus.PausedByMachine;
            }
        }
    }

    // A pause or a resume made in Ops, taken once, when first seen, over whatever the machine did before:
    // the reply repeats it until a newer one, and a hand's act after it holds.
    public void Take(HarnessAct act)
    {
        lock (_gate)
        {
            if (act.Id == _opsAct) return;
            _opsAct = act.Id;
            if (act.Kind == HarnessAct.Resume) Resume(PauseKind.Ops);
            else Pause(string.IsNullOrWhiteSpace(act.Why) ? "Ops" : act.Why, PauseKind.Ops);
        }
    }

    // A step every job shares failed: the harness stops starting work and names the step, and the
    // stories stay as they were. A hand's pause already holding stays the hand's.
    void PauseShared(SharedStepException e)
    {
        lock (_gate)
        {
            if (_paused is null || _sharedPause)
            {
                _paused = e.Message;
                _pausedByOps = false;
                _pausedSince ??= DateTimeOffset.UtcNow;
                _sharedPause = true;
                _sharedProbe = e.Probe;
                Persist();
            }
        }
        log.LogWarning(e, "paused ({Kind}): {Why}", PauseKind.SharedStep, e.Message);
    }

    // Run again at the head of every pass while a shared step holds the pause; the first success lifts it, unless a restart is draining.
    internal async Task LiftSharedPause()
    {
        Func<Task>? probe;
        lock (_gate) probe = _sharedPause && !_restarting ? _sharedProbe : null;
        if (probe is null) return;
        try
        {
            await probe();
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log.LogWarning("still paused ({Kind}): {Why}", PauseKind.SharedStep, e.Message);
            return;
        }
        lock (_gate)
        {
            if (!_sharedPause || _restarting) return;
            _paused = null;
            _pausedSince = null;
            _sharedPause = false;
            _sharedProbe = null;
            Persist();
        }
        log.LogInformation("resumed: the shared step passes again");
    }

    // A hand's stop of one running job: it is cancelled as the host's stop cancels it, and ends as `stopped`
    // with who, when and why said; its story takes `hand` (HandStopped). False where no running job has that id.
    public bool Stop(string id, string by = "a hand", string? why = null)
    {
        if (!_running.TryGetValue(id, out var running)) return false;
        var stop = new HandStop(by, DateTimeOffset.UtcNow, why);
        _handStopped.TryAdd(id, stop);
        log.LogWarning("{Item} [{Id}] {Outcome}", running.Item, id, stop.Outcome);
        try
        {
            _stops.GetOrAdd(id, _ => CancellationTokenSource.CreateLinkedTokenSource(_jobsStop.Token)).Cancel();
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        return true;
    }

    // A deploy's restart: the host stops by itself the moment the last job ends, for whatever
    // supervises it (systemd, the SCM) to start the binary now in place. Nobody has to come back and
    // finish it. The drain lasts as long as the jobs running now may (each has its own limit), and
    // meanwhile the line does not stand: what is due to end before them still starts (DrainTakes).
    // within is a hand's bound: past it, what still runs is cut as on any stop.
    public void Restart(string why, TimeSpan? within = null)
    {
        var now = DateTimeOffset.UtcNow;
        var by = DrainEnd(_running.Values.Select(r => (r.Started, LimitOf(r.Item))), now);
        DateTimeOffset until;
        _restarting = true;
        lock (_gate)
        {
            until = _drainBy is { } known && known > by ? known : by;
            _drainBy = until;
            if (within is { } bound) _cutAt = _cutAt is { } cut && cut < now + bound ? cut : now + bound;
            _restartReason = $"restart: {why} — draining until {_drainBy:HH:mm} UTC{(_cutAt is { } at ? $", cut at {at:HH:mm}" : "")}; only what ends before starts";
            if (_paused is null)
            {
                _paused = _restartReason;
                _pausedByOps = false;
                _pausedSince ??= DateTimeOffset.UtcNow;
                _restartPause = true;
            }
        }
        log.LogWarning("paused ({Kind}) until {DrainBy:HH:mm} UTC: {Why}", PauseKind.Restart, until, why);
        StopIfDrained();
    }

    // By when a restart asked for restarts the host, whatever else pauses it meanwhile: the drain's end,
    // or a hand's bound before it. Null while none is asked.
    public DateTimeOffset? RestartsBy
    {
        get
        {
            lock (_gate)
            {
                return !_restarting ? null : _cutAt is { } cut && cut < _drainBy ? cut : _drainBy;
            }
        }
    }

    // When the jobs running at a restart's asking may end at the latest: each one's start plus its limit.
    internal static DateTimeOffset DrainEnd(IEnumerable<(DateTimeOffset Started, TimeSpan Limit)> running, DateTimeOffset now)
    {
        return running.Select(r => r.Started + r.Limit).Append(now).Max();
    }

    // How long a job of this item may run: its worker's minutes, twice for main's gate (MainGateJob.Timeout),
    // and a pin's gate that runs the browser suites the cuts' time for them besides (GateJob.SuitesTime).
    // An item no worker stands behind (a walk of a published release) is short.
    TimeSpan LimitOf(WorkItem item)
    {
        if (item.Worker is not { } name || !options.Value.Workers.ContainsKey(name)) return TimeSpan.FromMinutes(10);
        var minutes = jobs.StepOf(item).Minutes;
        var limit = TimeSpan.FromMinutes(item.Kind == WorkKind.Main ? minutes * 2 : minutes);
        return item.Suites ? limit + GateJob.SuitesTime(options.Value, jobs.Repo.Name) : limit;
    }

    // Whether the only thing holding new work is a restart's drain, and until when it lasts.
    DateTimeOffset? Draining
    {
        get
        {
            lock (_gate)
            {
                return _restarting && _restartPause && !_sharedPause ? _drainBy : null;
            }
        }
    }

    // What a drain still starts: a job whose whole limit fits before the drain's end. A wait in line
    // for a build turn is not in a limit, so a job that stands in one can outlast the drain a little.
    internal static bool DrainTakes(DateTimeOffset now, TimeSpan limit, DateTimeOffset drainBy)
    {
        return now + limit <= drainBy;
    }

    void StopIfDrained()
    {
        if (!_restarting) return;
        DateTimeOffset? cut;
        lock (_gate) cut = _cutAt;
        if (!_running.IsEmpty && cut is { } at && DateTimeOffset.UtcNow >= at)
        {
            log.LogWarning("the restart's bound passed with {Running} job(s) running — cutting them for the restart", _running.Count);
            Environment.ExitCode = 75;
            lifetime.StopApplication();
            return;
        }
        if (!_running.IsEmpty) return;
        log.LogWarning("drained — stopping for the restart");
        // Not zero: a supervisor that restarts only on failure restarts this too.
        Environment.ExitCode = 75;
        lifetime.StopApplication();
    }

    // Under _gate. The pause a restart itself set is not kept (the next run starts working); a hand's is.
    // Take-new is kept only when a hand moved it off its setting.
    void Persist()
    {
        var kept = !_restartPause && !_sharedPause;
        state.Set(kept ? _paused : null, kept ? _pausedSince : null, _quotaUntil, Flip(), _opsTakeNew, _opsAct, kept && _paused is not null && _pausedByOps, _handTakeNew is null ? null : _handTakeNewAt);
    }

    // A hand's pause, the shared step's and the quota wall lift; a pending restart stays and keeps draining.
    public void Resume()
    {
        Resume(PauseKind.Hand);
    }

    void Resume(PauseKind by)
    {
        PauseKind? lifted;
        lock (_gate)
        {
            lifted = _paused is null || _restartPause ? null : _sharedPause ? PauseKind.SharedStep : _pausedByOps ? PauseKind.Ops : PauseKind.Hand;
            if (!_restarting)
            {
                _pausedSince = null;
            }
            else if (!_restartPause)
            {
                _pausedSince = DateTimeOffset.UtcNow;
            }
            _paused = _restarting ? _restartReason : null;
            _pausedByOps = false;
            _quotaUntil = null;
            _restartPause = _restarting;
            _sharedPause = false;
            _sharedProbe = null;
            Persist();
        }
        // Two templates: the log store keeps a record's template and drops its text, so the name rides in it.
        if (lifted is { } kind && by == PauseKind.Ops) log.LogInformation("resumed by Ops: the {Kind} pause lifted", kind);
        else if (lifted is { } held) log.LogInformation("resumed by a hand: the {Kind} pause lifted", held);
        Wake();
    }

    // The running jobs are cancelled and given time to put their stories back (labels, locks,
    // stage) before the host goes: a job cut off mid-cleanup strands its story.
    public override async Task StopAsync(CancellationToken ct)
    {
        await _jobsStop.CancelAsync();
        await _setupStop.CancelAsync();
        await base.StopAsync(ct);
        await _keeping;
        Task late;
        lock (_reconfiguring) late = _lateSetup;
        await late;
        var sailing = _sailing.Values.ToArray();
        if (sailing.Length > 0)
        {
            await Task.WhenAny(Task.WhenAll(sailing), Task.Delay(TimeSpan.FromSeconds(60), CancellationToken.None));
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var o = options.Value;
        jobs.Verbs = this;
        jobs.Release = LetGo;
        jobs.Acquire = TakeLock;
        metrics.PausedFor(() => { lock (_gate) return _pausedSince is { } at ? (DateTimeOffset.UtcNow - at).TotalSeconds : 0; });
        log.LogInformation("harness on {Machine}, mode {Mode}, limits {Agents} agents / {Builds} builds / {Browsers} browsers, {Gate}, work in {Root}",
            o.Machine, o.Mode, o.Agents, o.Builds, o.Browsers, GateLine(o), o.WorkRoot);
        log.LogInformation("workers: {Workers}", string.Join(", ", _workers.Select(w => w.Name)));
        if (_workers.Any(w => w.Kind == WorkKind.Analyze) && !ReadDoorReached(o.PublicUrl))
        {
            log.LogWarning("Harness:PublicUrl {Url} is not loopback: the read door answers a loopback Host alone, so every analyst's harness tool is refused", o.PublicUrl);
        }
        string? kept;
        PauseKind keptBy;
        lock (_gate) (kept, keptBy) = (_paused, _pausedByOps ? PauseKind.Ops : PauseKind.Hand);
        if (kept is not null) log.LogWarning("paused ({Kind}), kept from before this start; it holds until a resume: {Why}", keptBy, kept);
        stats.Begun(Version(), DateTimeOffset.UtcNow);
        // The host's stopping signal comes before this service's stop token.
        using (var starting = CancellationTokenSource.CreateLinkedTokenSource(stop, lifetime.ApplicationStopping))
        {
            try
            {
                await SetUp(starting.Token);
                if (o.Mode == HarnessMode.Live) await EnsureLabels(starting.Token);
                await CheckBrowsers(starting.Token);
            }
            catch (OperationCanceledException) when (starting.IsCancellationRequested)
            {
                return;
            }
        }

        if (o.Mode == HarnessMode.Live) _keeping = KeepLocks(stop);
        while (!stop.IsCancellationRequested)
        {
            // A wake ends the wait below, never this hold; a job that ends limited while it holds pushes it further.
            while (HeldFor(LimitedUntil, DateTimeOffset.UtcNow) is { } held)
            {
                log.LogWarning("provider rate limit — next pass in {Seconds:F0}s", held.TotalSeconds);
                try
                {
                    await Task.Delay(held, stop);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested)
                {
                    return;
                }
            }
            var pass = await RunPass(o, stop);
            lock (_gate) _last = pass;
            var idle = _running.IsEmpty && pass.WouldTake.Count == 0;
            var wait = NextWait(idle, o);
            try
            {
                await _wake.WaitAsync(wait, stop);
                // A burst of wakes (several jobs ending together) folds into one pass.
                while (_wake.CurrentCount > 0) await _wake.WaitAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
        }
    }

    // Every beat, on its own clock: a pass held by the code host, a limit or a long plan does not hold
    // the renewal back, so a lock whose job lives never looks like a dead harness's (Lapsed). A beat
    // inside a limit's hold sends nothing; one a limit fails holds the passes as a limited pass does.
    internal async Task KeepLocks(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Beat);
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                if (HeldFor(LimitedUntil, DateTimeOffset.UtcNow) is not null) continue;
                try
                {
                    foreach (var lost in await RenewLocks(locks, _running.Values.ToList(), options.Value.Machine, _instance, DateTimeOffset.UtcNow, log, stop, jobs.Freed, jobs.Taken)) Lose(lost);
                }
                catch (Exception e) when (!stop.IsCancellationRequested)
                {
                    if (e is ProviderException { RetryAfter: { } after })
                    {
                        lock (_gate) _limitedUntil = LaterWall(_limitedUntil, DateTimeOffset.UtcNow + LimitHold(after));
                    }
                    // The provider's body stays in the exception's message, which never travels: its status alone does.
                    if (e is ProviderException { Status: { } status }) log.LogWarning("locks left unrenewed for the next beat — the provider answered {ProviderStatus}", status);
                    else log.LogWarning("locks left unrenewed for the next beat — {Failure}", e.GetType().Name);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
    }

    // A running gate's story lock let go (JobContext.LetGo): the story is free for its review while the
    // gate runs its selected run, and the gate holds only its slot and its build turn.
    async Task<bool> LetGo(WorkItem item)
    {
        if (item.Story is not { } n || _running.Values.FirstOrDefault(r => ReferenceEquals(r.Item, item)) is not { } running) return false;
        try
        {
            return await locks.Release(n, new LockHolder(options.Value.Machine, running.Id, item.Kind.ToString(), running.Started, _instance), CancellationToken.None);
        }
        catch (Exception e) when (e is ProviderException or IOException)
        {
            log.LogWarning("{Item}: #{Story}'s lock was not let go ({Error}) — the gate keeps it", item, n, e.Message);
            return false;
        }
    }

    // The lock of a story a running job filed or found (JobContext.Take): a release job's red, held to its cut.
    async Task<bool> TakeLock(WorkItem item, int n)
    {
        if (_running.Values.FirstOrDefault(r => ReferenceEquals(r.Item, item)) is not { } running) return false;
        try
        {
            return await locks.TryAcquire(n, new LockHolder(options.Value.Machine, running.Id, item.Kind.ToString(), DateTimeOffset.UtcNow, _instance), CancellationToken.None);
        }
        catch (Exception e) when (e is ProviderException or IOException)
        {
            log.LogWarning("{Item}: #{Story}'s lock was not taken ({Error})", item, n, e.Message);
            return false;
        }
    }

    // The beat KeepLocks renews on.
    internal TimeSpan Beat { get; init; } = Markers.ClaimBeat;

    // A job whose lock another harness took while it ran stops, and writes nothing more: its story or its
    // cut is that harness's now (JobContext.Lost). A job already ending is left to end.
    void Lose(RunningJob r)
    {
        lock (_losing)
        {
            if (!_running.ContainsKey(r.Id)) return;
            jobs.Lose(r.Item);
        }
        log.LogWarning("{Item} [{Id}]: its lock went to another harness — the job stops and writes nothing more", r.Item, r.Id);
        try
        {
            _stops.GetOrAdd(r.Id, _ => CancellationTokenSource.CreateLinkedTokenSource(_jobsStop.Token)).Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    // Every running job's locks, its story's and its cut's, rewritten as shown alive now: a lock whose
    // job lives on never lapses, however long the job runs. One the provider fails to renew without a
    // limit is renewed at the next beat: the lapse holds two more. The jobs returned hold a lock no
    // longer theirs: it lapsed while they ran, and another harness may be building the story or
    // cutting the product now.
    internal static async Task<IReadOnlyList<RunningJob>> RenewLocks(IStoryLock locks, IReadOnlyList<RunningJob> running, string machine, string instance, DateTimeOffset now, ILogger log, CancellationToken ct, Func<WorkItem, bool>? freed = null, Func<WorkItem, int?>? taken = null)
    {
        var lost = new List<RunningJob>();
        foreach (var r in running)
        {
            var holder = new LockHolder(machine, r.Id, r.Item.Kind.ToString(), now, instance);
            try
            {
                if ((r.Item.Story ?? taken?.Invoke(r.Item)) is { } n && !(freed?.Invoke(r.Item) ?? false) && !await locks.Renew(n, holder, ct))
                {
                    log.LogWarning("{Item}: #{Story}'s lock is no longer this job's — another harness may be building the story", r.Item, n);
                    lost.Add(r);
                    continue;
                }
                if (CutOf(r.Item) is { } cut && !await locks.Renew(cut, holder, ct))
                {
                    log.LogWarning("{Item}: {Lock} is no longer this job's — another harness may be cutting it", r.Item, cut);
                    lost.Add(r);
                }
            }
            catch (ProviderException e) when (Broke(e) && !ct.IsCancellationRequested)
            {
                if (e.Status is { } status) log.LogWarning("{Item}: lock left unrenewed for the next beat — the provider answered {ProviderStatus}", r.Item, status);
                else log.LogWarning("{Item}: lock left unrenewed for the next beat — the provider did not answer", r.Item);
            }
        }
        return lost;
    }

    // Locks nobody holds any more. This machine's that no running or starting job of this run owns died
    // with their job, in this run or an earlier one; anyone's lapsed is a job whose harness stopped
    // (Lapsed, KeepLocks). A lock the provider fails to read or release without a limit stays for the next
    // pass's sweep: one left behind holds nothing up for a pass, and a limit still fails the pass. The
    // listing reads each holder, so one that fails that way skips the sweep for the pass.
    async Task SweepLocks(CancellationToken ct)
    {
        IReadOnlyDictionary<int, LockHolder> held;
        try
        {
            held = await locks.Holders(ct);
        }
        catch (ProviderException e) when (Broke(e) && !ct.IsCancellationRequested)
        {
            if (e.Status is { } status) log.LogWarning("lock sweep left for the next pass — the provider answered {ProviderStatus}", status);
            else log.LogWarning("lock sweep left for the next pass — the provider did not answer");
            return;
        }
        foreach (var n in held.Keys)
        {
            try
            {
                if (await locks.Holder(n, ct) is not { } h) continue;
                var owned = _starting.ContainsKey(n) || _running.Values.Any(r => jobs.Holds(r.Item, n));
                if (SweepReason(h, options.Value.Machine, _instance, owned, DateTimeOffset.UtcNow) is not { } why) continue;
                if (await locks.Release(n, h, ct))
                {
                    log.LogWarning("#{Story}: lock released — {Why}", n, why);
                }
            }
            catch (ProviderException e) when (Broke(e) && !ct.IsCancellationRequested)
            {
                if (e.Status is { } status) log.LogWarning("#{Story}: lock left for the next pass — the provider answered {ProviderStatus}", n, status);
                else log.LogWarning("#{Story}: lock left for the next pass — the provider did not answer", n);
            }
        }
    }

    // A cut's lock no job holds any more: this machine's own with no cut of that product running or
    // starting (it died with its job, in this run or an earlier one: a machine runs one harness), and
    // anyone's lapsed (Lapsed). One the provider fails to release, or a listing it fails to read, without
    // a limit, is left for the next pass as a story's is.
    async Task SweepCutLocks(CancellationToken ct)
    {
        IReadOnlyDictionary<string, LockHolder> named;
        try
        {
            named = await locks.Named(ct);
        }
        catch (ProviderException e) when (Broke(e) && !ct.IsCancellationRequested)
        {
            if (e.Status is { } status) log.LogWarning("cut lock sweep left for the next pass — the provider answered {ProviderStatus}", status);
            else log.LogWarning("cut lock sweep left for the next pass — the provider did not answer");
            return;
        }
        foreach (var (name, h) in named.Where(l => !ReleaseRings.IsRecord(l.Key)))
        {
            var owned = _cutting.ContainsKey(name) || _running.Values.Any(r => CutOf(r.Item) == name || name == ReleaseJob.TurnLock && r.Item.Kind == WorkKind.Release);
            var why = h.Machine == options.Value.Machine && !owned ? "its cut died with an earlier job of this machine"
                : Lapsed(h, DateTimeOffset.UtcNow);
            try
            {
                if (why is not null && await locks.Release(name, h, ct)) log.LogWarning("{Lock}: lock released — {Why}", name, why);
            }
            catch (ProviderException e) when (Broke(e) && !ct.IsCancellationRequested)
            {
                if (e.Status is { } status) log.LogWarning("{Lock}: lock left for the next pass — the provider answered {ProviderStatus}", name, status);
                else log.LogWarning("{Lock}: lock left for the next pass — the provider did not answer", name);
            }
        }
    }

    // A call the provider failed without a limit: a break as ProviderWait reckons one.
    static bool Broke(ProviderException e)
    {
        return e.RetryAfter is null && ProviderWait(e) is not null;
    }

    // Once, at a live start: each of the harness's own labels the board lacks, created. One it holds, in any
    // case, gets no write. What fails stops nothing: the log and the status say it.
    internal async Task EnsureLabels(CancellationToken ct)
    {
        IReadOnlyList<string> known;
        try
        {
            known = await board.KnownLabels(ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            _labelsFailing = "the board's labels could not be read at the start: none it lacks was created";
            log.LogWarning(e, "the board's labels could not be read — none it lacks was created");
            return;
        }
        var missing = Labels.All.Where(l => l != Labels.WalkOnTest || jobs.Options.HasRings).Except(known, StringComparer.OrdinalIgnoreCase).ToList();
        var created = new List<string>();
        foreach (var label in missing)
        {
            try
            {
                await board.CreateLabel(label, ct);
                created.Add(label);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "label {Label} could not be created on the board", label);
                // The provider's limit or its failure is every label's: each more would hold the start for its wait.
                if (ProviderWait(e) is not null) break;
            }
        }
        if (created.Count > 0) log.LogInformation("labels created on the board: {Labels}", string.Join(", ", created));
        var lacking = string.Join(", ", missing.Except(created));
        if (lacking.Length == 0) return;
        _labelsFailing = $"labels the board lacks and the harness could not create: {lacking}";
        log.LogWarning("labels the board lacks and this harness could not create: {Labels}", lacking);
    }

    // Once, at start: every slot's browser, when a worker builds stories here.
    async Task CheckBrowsers(CancellationToken ct)
    {
        if (!_workers.Any(w => w.Kind == WorkKind.Dev)) return;
        for (var slot = 1; slot <= workspace.Count; slot++)
        {
            try
            {
                await Browsers.Check(slot, ct);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "slot {Slot}: the browser check could not run", slot);
            }
        }
        log.LogInformation("browser checks: {Slots}", string.Join(", ", Browsers.Slots));
        Browsers.ReportMachine();
    }

    // A pass's own answer to whether a build round may go on a slot: a slot is checked at most once a pass.
    // In Debug nothing is launched: the last check answers.
    internal static Func<int, Task<bool>> Usable(BrowserCheck browsers, bool launch, CancellationToken stop)
    {
        if (!launch) return slot => Task.FromResult(!browsers.Failed(slot));
        var known = new Dictionary<int, bool>();
        return async slot =>
        {
            if (known.TryGetValue(slot, out var ok)) return ok;
            return known[slot] = await browsers.Usable(slot, stop);
        };
    }

    // The items that fit, walked as Start will take their slots: a build round (Dev) never goes on a slot
    // whose browser check fails, and a failed slot it would have taken is checked again first, so a slot a
    // hand fixed gets work with no restart. A round with only failed slots free is held: it does not
    // start, so its story is not claimed and moves nowhere. An item with no free slot at all is left as it
    // was (Start finds none).
    internal static async Task<(List<WorkItem> Placed, List<(WorkItem Item, List<int> Slots)> Held)> Place(
        IReadOnlyList<WorkItem> take, (IReadOnlyList<int> Free, IReadOnlyDictionary<int, string> Kept) slots, Func<int, Task<bool>> usable)
    {
        var free = slots.Free.ToList();
        var kept = new Dictionary<int, string>(slots.Kept);
        var placed = new List<WorkItem>();
        var held = new List<(WorkItem, List<int>)>();
        foreach (var item in take)
        {
            var (warm, keep) = SlotOf(item);
            var refused = new List<int>();
            (int Slot, string? Key)? chosen = null;
            while (Workspace.Pick(free.Except(refused).ToList(), kept, warm, keep) is { } pick)
            {
                if (item.Kind != WorkKind.Dev || await usable(pick.Slot))
                {
                    chosen = pick;
                    break;
                }
                refused.Add(pick.Slot);
            }
            if (chosen is { } c)
            {
                free.Remove(c.Slot);
                if (c.Key is { } key) kept[c.Slot] = key;
                placed.Add(item);
            }
            else if (refused.Count > 0)
            {
                held.Add((item, refused));
            }
            else
            {
                placed.Add(item);
            }
        }
        return (placed, held);
    }

    // The slot a job would find warm, and whether it keeps one. A builder keeps its story's, and that
    // story's gate runs where the builder built; a gate of a PR no builder made here runs on main's,
    // its branch on top. Main's own builds (its gate, a cut and its suite, the integration run) keep a
    // slot that follows main, and a second one for two of them at once. Everything else is a guest.
    internal static (IReadOnlyList<string> Warm, bool Keep) SlotOf(WorkItem item)
    {
        return item.Kind switch
        {
            WorkKind.Dev when item.Story is { } n => ([$"story:{n}"], true),
            WorkKind.Gate when item.Story is { } n => ([$"story:{n}", MainSlot, MainSlot2], false),
            WorkKind.Gate => ([MainSlot, MainSlot2], false),
            WorkKind.Main or WorkKind.Release => ([MainSlot, MainSlot2], true),
            _ => ([], false),
        };
    }

    const string MainSlot = "main";
    const string MainSlot2 = "main-2";

    // The fleet-wide lock a product's cut runs under, whoever planned or sent it; and a pin's gate's:
    // two machines that read its head alike do not both run every browser suite at it, nor both push
    // main into its branch (PinMeets).
    internal static string? CutOf(WorkItem item)
    {
        return item.Kind == WorkKind.Release && item.Product is { } product ? $"release-{product}"
            : item is { Kind: WorkKind.Gate, Story: null, PrRepo: null, Pr: { } pin } ? PinOffers.LockOf(pin)
            : IsScheduled(item.Kind) && item.Worker is { } worker ? $"{item.Kind.ToString().ToLowerInvariant()}-{worker}" : null;
    }

    internal static string? SweepReason(LockHolder h, string machine, string instance, bool owned, DateTimeOffset now)
    {
        // A machine runs one harness: a lock an earlier run of this machine took is no job's now, however
        // that run ended (a stop that was cut before its jobs let go leaves them behind).
        if (h.Machine == machine && h.Instance != instance) return "left by an earlier run of this machine";
        if (h.Machine == machine && !owned) return "its job died with an earlier run";
        return Lapsed(h, now);
    }

    // A lock stands Markers.ClaimLapse with no renewal, as a cut's claim does: past it, its harness stopped
    // (crashed, shut down, slept) and any harness may take what it held.
    internal static string? Lapsed(LockHolder h, DateTimeOffset now)
    {
        return now - h.At > Markers.ClaimLapse ? $"not renewed by {h.Machine} for over {Markers.ClaimLapse.TotalMinutes:F0} minutes" : null;
    }

    // A story closed outside the harness keeps its column until something moves it, and the board
    // shows it there: whatever was closed in the last two days stands in Closed. A story the board refuses
    // to move costs neither the pass nor the other stories: it is tried again on the next.
    internal async Task SweepClosed(CancellationToken ct)
    {
        foreach (var (n, stage) in await board.ClosedSince(DateTimeOffset.UtcNow.AddDays(-2), ct))
        {
            if (stage == Stages.Closed) continue;
            try
            {
                await board.SetStage(n, Stages.Closed, ct);
            }
            catch (ProviderException e)
            {
                log.LogWarning("#{Story}: closed but in {Stage}, and not moved to {Closed}: {Error}", n, stage, Stages.Closed, e.Message);
                continue;
            }
            log.LogInformation("#{Story}: closed but in {Stage} — moved to {Closed}", n, stage, Stages.Closed);
        }
    }

    // Once, at the first board read: the In-Progress stories no job of this run holds, the ones a
    // crash or a hard kill left waiting for nobody.
    async Task SayOrphans(BoardSnapshot read, CancellationToken ct)
    {
        if (_orphansSaid) return;
        _orphansSaid = true;
        var held = _running.Values.Select(r => r.Item.Story ?? jobs.Taken(r.Item)).ToHashSet();
        // A release issue stands there while its release runs, between its jobs too.
        foreach (var i in read.Issues.Where(i => i.Stage == Stages.InProgress && i.SubIssues == 0 && !held.Contains(i.Number) && !ReleaseIssues.Is(i, options.Value.Board.ReleaseLabel)))
        {
            // Another machine's lock is a job somewhere else; this machine's is a dead run's.
            if (read.LockHolders.ContainsKey(i.Number)
                && await locks.Holder(i.Number, ct) is { } h
                && h.Machine != options.Value.Machine) continue;
            log.LogWarning("#{Story}: In-Progress with no job running ({Claimed}) — nothing holds it", i.Number, i.Has(Labels.Claimed) ? "claimed" : "unclaimed");
        }
    }

    Flight OwnFlight()
    {
        var items = _running.Values.Select(r => r.Item).ToList();
        return new Flight(
            items.Where(i => i.Kind == WorkKind.Dev).Select(i => i.Story!.Value).ToHashSet(),
            items.Where(i => i.Kind is WorkKind.Review or WorkKind.Gate && !jobs.Freed(i) && jobs.Repos.IsDefault(jobs.RepoOf(i).Name)).Select(i => i.Pr!.Value).ToHashSet(),
            items.Where(i => i.Kind == WorkKind.Analyze).Select(i => i.Story!.Value).ToHashSet(),
            items.Any(i => i.Kind == WorkKind.Qa),
            items.Where(i => i.Kind == WorkKind.Release).Select(i => i.Workflow!).ToHashSet())
        {
            ReviewElsewhere = items.Where(i => i.Kind is WorkKind.Review or WorkKind.Gate && !jobs.Freed(i) && !jobs.Repos.IsDefault(jobs.RepoOf(i).Name)).Select(i => (jobs.RepoOf(i).Name, i.Pr!.Value)).ToHashSet(),
            MainGating = items.Any(i => i.Kind == WorkKind.Main),
            TestStories = items.Where(i => i.Kind == WorkKind.Qa && i.Story is not null).Select(i => i.Story!.Value).ToHashSet(),
            ShipTags = items.Where(i => i.Kind == WorkKind.Ship).Select(i => i.Tag!).ToHashSet(),
        };
    }

    // A release worker's day's cut is due from its schedule's last firing until a cut is tried after
    // it. Tried means a cut mark on main, whichever harness left it: the default repository's main,
    // or the main of the repository the worker releases (foreign, by name). One that waits for its
    // Needs is said in the notes, with why.
    internal static (IReadOnlyList<string> Due, IReadOnlyList<string> Notes) DueReleases(IReadOnlyList<Worker> workers, IReadOnlyList<StatusMark> home, IReadOnlyDictionary<string, IReadOnlyList<StatusMark>> foreign, DateTimeOffset now)
    {
        var due = new List<string>();
        var notes = new List<string>();
        foreach (var w in workers.Where(w => w.Kind == WorkKind.Release && w.Options.When.Schedule is not null))
        {
            var marks = w.Options.Repository is { } r && foreign.TryGetValue(r, out var f) ? f : home;
            var product = w.Options.Product!.ToLowerInvariant();
            var schedule = w.Options.When.Schedule!;
            if (Conditions.LastFiring(schedule, now) is not { } fired
                || StatusMark.LastAt(marks, Markers.CutContext(product)) is { } tried && tried >= fired
                || CutHeld(marks, product, fired, now)) continue;
            if (NeedWaits(marks, w.Options.Needs, fired, NSail.Dates.Zones.Find(schedule.TimeZone)) is { } why)
            {
                notes.Add($"{w.Options.Product}'s day's cut waits for its {w.Options.Needs} check: {why}");
                continue;
            }
            due.Add(w.Options.ReleaseKey!);
        }
        // A check a release issue's cut asked for is due at once, whatever its schedule, until it answers.
        foreach (var w in workers.Where(w => w.Kind == WorkKind.Release && w.Options is { Product: not null, ReleaseKey: { } key } && !due.Contains(key)))
        {
            var marks = w.Options.Repository is { } r && foreign.TryGetValue(r, out var f) ? f : home;
            var product = w.Options.Product!.ToLowerInvariant();
            if (ReleaseIssues.Asked(marks, product) && !CutHeld(marks, product, DateTimeOffset.MinValue, now)) due.Add(w.Options.ReleaseKey!);
        }
        return (due, notes);
    }

    // The release keys whose issue's cut waits for the check its worker needs (WorkerOptions.Needs), and
    // why: the check was asked for and has not answered, or its newest verdict is red on main's head — a
    // red behind the head says nothing of it, and the release asks again there.
    internal static IReadOnlyDictionary<string, string> ReleaseHolds(IReadOnlyList<Worker> workers, IReadOnlyList<StatusMark> marks, string? head)
    {
        var holds = new Dictionary<string, string>();
        foreach (var w in workers.Where(w => w.Kind == WorkKind.Release && w.Options is { Needs: not null, ReleaseKey: not null, Repository: null }))
        {
            var check = w.Options.Needs!.ToLowerInvariant();
            if (ReleaseIssues.Asked(marks, check))
            {
                var at = StatusMark.NewestOrPending(marks, Markers.AskedContext(check))!.Sha;
                holds[w.Options.ReleaseKey!] = $"asked for at {at[..Math.Min(8, at.Length)]}, no verdict since";
            }
            else if (StatusMark.Newest(marks, Markers.SuiteContext(check)) is { Ok: false } red && (head is null || red.Sha == head))
            {
                holds[w.Options.ReleaseKey!] = $"red at {red.Sha[..Math.Min(8, red.Sha.Length)]}";
            }
        }
        return holds;
    }

    // A release worker's rehearsal is due from its Rehearse's newest firing until one is tried after it,
    // whichever harness left the mark: a missed firing is not made up. One held back while a run of the
    // product's suite is under way on any harness of the fleet, and one this machine tried and skipped
    // (its job quiet, ReleaseJob.Rehearse), are said in the notes.
    internal static (IReadOnlyList<string> Due, IReadOnlyList<string> Notes) DueRehearsals(IReadOnlyList<Worker> workers, IReadOnlyList<StatusMark> marks, IEnumerable<JobRecord> jobs, DateTimeOffset now)
    {
        var due = new List<string>();
        var notes = new List<string>();
        foreach (var w in workers.Where(w => w.Kind == WorkKind.Release && w.Options.Repository is null))
        {
            if (w.Options.Rehearse is not { } schedule || Conditions.LastFiring(schedule, now) is not { } fired) continue;
            var product = w.Options.Product!.ToLowerInvariant();
            if (StatusMark.LastAt(marks, Markers.RehearsedContext(product)) is { } tried && tried >= fired)
            {
                var work = new WorkItem(WorkKind.Release, null, null, "release", ReleaseJob.Rehearsal, w.Options.ReleaseKey, ProductName: w.Options.Product).ToString();
                if (jobs.Where(j => j.Work == work && j.Started >= fired && j.Result == "quiet").MaxBy(j => j.Started) is { } skipped)
                {
                    notes.Add($"{w.Options.Product}'s rehearsal skipped: {skipped.Outcome}");
                }
                continue;
            }
            if (CutHeld(marks, product, DateTimeOffset.MinValue, now))
            {
                notes.Add($"{w.Options.Product}'s rehearsal skipped: a run of its suite is under way on the fleet");
                continue;
            }
            due.Add(w.Options.ReleaseKey!);
        }
        return (due, notes);
    }

    // The marks along the main of each other repository a Release worker cuts, read once a pass.
    async Task<IReadOnlyDictionary<string, IReadOnlyList<StatusMark>>> ForeignMarks(CancellationToken ct)
    {
        var marks = new Dictionary<string, IReadOnlyList<StatusMark>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _workers.Where(w => w.Kind == WorkKind.Release && w.Options.Repository is not null).Select(w => w.Options.Repository!).Where(r => !jobs.Repos.IsDefault(r)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            marks[name] = await jobs.Repos.Of(name).Statuses(ct: ct);
        }
        return marks;
    }

    // A cut that needs another worker's suite waits for that suite's verdict of the day: its newest
    // one green, and said since the firing. A red one holds the cut until its fix's run is green. Why it
    // still waits, the firing's time in the schedule's zone; null when it waits for nothing.
    internal static string? NeedWaits(IReadOnlyList<StatusMark> marks, string? needs, DateTimeOffset fired, TimeZoneInfo zone)
    {
        if (needs is null) return null;
        var said = StatusMark.Newest(marks, Markers.SuiteContext(needs.ToLowerInvariant()));
        if (said is { Ok: false }) return $"red at {said.Sha[..Math.Min(8, said.Sha.Length)]}";
        if (said is not null && said.At >= fired) return null;
        return $"no verdict since the firing at {TimeZoneInfo.ConvertTime(fired, zone):HH:mm}";
    }

    // A harness holds the cut while its newest claim since the firing is unreleased and was renewed inside the lapse.
    internal static bool CutHeld(IReadOnlyList<StatusMark> marks, string product, DateTimeOffset fired, DateTimeOffset now)
    {
        var claim = marks.Where(m => m.Context == Markers.HeldContext(product) && m.At >= fired).OrderByDescending(m => m.At).FirstOrDefault();
        return claim is { Ok: false } && now - claim.At < Markers.ClaimLapse;
    }

    // The workers that run once per firing of their schedule, fleet-wide: a Standup's mail, a Packages' prune.
    internal static bool IsScheduled(WorkKind kind)
    {
        return kind is WorkKind.Standup or WorkKind.Packages;
    }

    // A scheduled worker's run is due from its schedule's last firing until one is done after it, by any
    // harness (its mark on main), and never twice at once.
    IReadOnlyList<string> DueScheduled(IReadOnlyList<StatusMark> marks, DateTimeOffset now)
    {
        var running = _running.Values.Where(r => IsScheduled(r.Item.Kind)).Select(r => r.Item.Worker).ToHashSet();
        return _workers.Where(w => w.Kind is { } kind && IsScheduled(kind) && !running.Contains(w.Name) && w.Options.When.Schedule is { } schedule
                && ScheduledDue(marks, Markers.ScheduledContext(kind, w.Name), Conditions.LastFiring(schedule, now)))
            .Select(w => w.Name).ToList();
    }

    internal static bool ScheduledDue(IReadOnlyList<StatusMark> marks, string context, DateTimeOffset? fired)
    {
        return fired is { } at && (StatusMark.LastAt(marks, context) is not { } done || done < at);
    }

    // A Watch worker's pass is due its period after the last one read, and never twice at once.
    IReadOnlyList<string> DueWatches(DateTimeOffset now)
    {
        var running = _running.Values.Where(r => r.Item.Kind == WorkKind.Watch).Select(r => r.Item.Worker).ToHashSet();
        return _workers.Where(w => w.Kind == WorkKind.Watch && !running.Contains(w.Name)
                && watches.Due(w.Name, TimeSpan.FromMinutes((w.Options.Every ?? WatchJob.DefaultEvery) + (w.Options.IngestLag ?? WatchJob.DefaultIngestLag)), now))
            .Select(w => w.Name).ToList();
    }

    // A job a hand sends (POST api/harness/runs): it skips the workers' order, filters and the machine's
    // limits, not the story's lock, Debug mode, a pause, the quota wall (for a job that needs an agent) or,
    // for a build round, the slots' browser check, which it runs again on a failed slot first. It runs as the first enabled worker of its kind (a release: of its product).
    public async Task<string?> Force(WorkItem item, CancellationToken ct = default)
    {
        var assigned = Assigned(item);
        if (_unready.GetValueOrDefault(assigned.Worker!)) throw (BusinessException)BusinessProblem.InvalidState($"the setup of {assigned.Worker} has not ended");
        if (ForceRefusal(options.Value.Mode, Paused, AgentsOffUntil, item.Kind) is { } refusal) throw (BusinessException)BusinessProblem.InvalidState(refusal);
        if (await HeldBy(Browsers, item, workspace.Free(), ct) is { } held) throw (BusinessException)BusinessProblem.InvalidState(held);
        return await Start(assigned, CancellationToken.None);
    }

    // The item as the worker that runs its kind, and its product's for a release, takes it.
    WorkItem Assigned(WorkItem item)
    {
        var worker = _workers.FirstOrDefault(w => w.Kind == item.Kind && (item.Kind != WorkKind.Release || string.Equals(w.Options.Product, item.ProductName, StringComparison.OrdinalIgnoreCase)))
            ?? throw new InvalidOperationException($"no worker runs {item.Kind}{(item.ProductName is { } p ? $" for {p}" : "")}");
        return item with { Worker = worker.Name, Workflow = item.Workflow ?? worker.Options.ReleaseKey, Browserless = worker.Options.Browserless };
    }

    // Why a forced item may not start for the slots' browser check: a build round whose free slots all
    // fail it, each checked again first.
    internal static async Task<string?> HeldBy(BrowserCheck browsers, WorkItem item, (IReadOnlyList<int> Free, IReadOnlyDictionary<int, string> Kept) slots, CancellationToken ct)
    {
        if (item.Kind != WorkKind.Dev) return null;
        var (_, held) = await Place([item], slots, Usable(browsers, launch: true, ct));
        if (held is not [var (_, failed)]) return null;
        return $"no free slot whose browser launches ({string.Join(", ", browsers.Slots.Where(s => failed.Contains(s.Slot)))})";
    }

    internal static string? ForceRefusal(HarnessMode mode, string? paused, DateTimeOffset? wall, WorkKind kind)
    {
        if (mode == HarnessMode.Debug) return "the harness is in Debug mode: it starts nothing";
        if (paused is { } why) return $"the harness is paused ({why})";
        if (wall is { } until && Capacity.Needs(kind).Contains(Resource.Agent)) return $"out of quota until {WallClock(until, DateTimeOffset.UtcNow)} UTC";
        return null;
    }

    // A wall can last days: past 20 hours the day goes with the hour, as the quota windows' resets do.
    public static string WallClock(DateTimeOffset at, DateTimeOffset now)
    {
        return at - now < TimeSpan.FromHours(20) ? $"{at:HH:mm}" : $"{at:ddd HH:mm}";
    }

    internal static DateTimeOffset LaterWall(DateTimeOffset? held, DateTimeOffset until)
    {
        return held is { } h && h > until ? h : until;
    }

    Dictionary<Resource, int> InUse()
    {
        return _running.Values.SelectMany(r => Capacity.Needs(r.Item)).GroupBy(r => r).ToDictionary(g => g.Key, g => g.Count());
    }

    // Every developer job running here, the builder a release's job seats on its red included.
    internal int Building()
    {
        return _running.Values.Count(r => r.Item.Kind == WorkKind.Dev) + jobs.BuildersWithin;
    }

    internal bool Settled(WorkItem item, IReadOnlyList<Board.Issue> issues)
    {
        if (item is not { Worker: { } w, Story: { } n } || !_settled.TryGetValue(SettledKey(w, n), out var at)) return false;
        if (!Touched(issues.FirstOrDefault(i => i.Number == n)?.TouchedAt, at)) return true;
        if (_settled.TryRemove(SettledKey(w, n), out _)) state.Settle(_settled);
        return false;
    }

    // A board that does not say when a story was touched never holds it settled.
    internal static bool Touched(DateTimeOffset? touched, DateTimeOffset settled)
    {
        return touched is not { } t || t > settled + SettleSkew;
    }

    // A story the board no longer reads (closed, gone) is nobody's to wait on.
    void Unsettle(IReadOnlyList<Board.Issue> issues)
    {
        var read = issues.Select(i => i.Number).ToHashSet();
        var gone = _settled.Keys.Where(k => !read.Contains(int.Parse(k[(k.LastIndexOf('#') + 1)..], CultureInfo.InvariantCulture))).ToList();
        if (gone.Count == 0) return;
        foreach (var k in gone) _settled.TryRemove(k, out _);
        state.Settle(_settled);
    }

    static string SettledKey(string worker, int story)
    {
        return $"{worker}#{story.ToString(CultureInfo.InvariantCulture)}";
    }

    // The newest cut a story waited for: the last one, or the ship of a release's build that brought it since.
    internal static DateTimeOffset? BroughtAt(WorkItem item, BoardSnapshot snapshot)
    {
        var builds = snapshot.Runs.Values.SelectMany(r => r.Builds).Where(b => item.Story is { } n && b.Shipped?.Contains(n) == true).Select(b => b.ShippedAt);
        return builds.Append(snapshot.LastCutAt).Max();
    }

    internal bool WalkedSinceCut(WorkItem item, DateTimeOffset? lastCut)
    {
        return item is { Kind: WorkKind.Qa, Story: { } n } && _walked.TryGetValue(n, out var at) && (lastCut is null || at > lastCut);
    }

    internal bool WalksLater(WorkItem item)
    {
        return item is { Kind: WorkKind.Qa, Story: { } n } && (Runs(_walkAgain, n) || Runs(_notLive, n));

        static bool Runs(ConcurrentDictionary<int, DateTimeOffset> clocks, int n)
        {
            return clocks.TryGetValue(n, out var at) && at > DateTimeOffset.UtcNow;
        }
    }

    // A walk's clock goes when the board shows its story out of the walks: in another column, or wearing a hold
    // that is not a job's lock (a hand's, which it lifts to have the story walked). A pass's plan says nothing of it:
    // a story walked or locked, or a Test worker whose conditions do not hold, is in no plan while it still waits.
    // A story held as walked that wore `unwalkable` is held only while it wears it: back among the walks without
    // the label, it is walked again before the next cut. Any other walked story keeps waiting for the cut.
    internal void Unwalked(IEnumerable<Board.Issue> issues)
    {
        foreach (var i in issues.Where(i => _walked.ContainsKey(i.Number)))
        {
            if (i.Has(Labels.Unwalkable)) _unwalkable.Add(i.Number);
            else if (i.Stage is Stages.Released or Stages.Qa && _unwalkable.Remove(i.Number)) _walked.TryRemove(i.Number, out _);
        }
        var waiting = issues.Where(i => i.Stage is Stages.Released or Stages.Qa && !HandHolds.Any(i.Has)).Select(i => i.Number).ToHashSet();
        foreach (var n in _walkAgain.Keys.Where(n => !waiting.Contains(n)).ToList()) _walkAgain.TryRemove(n, out _);
        foreach (var n in _notLive.Keys.Where(n => !waiting.Contains(n)).ToList()) _notLive.TryRemove(n, out _);
    }

    static readonly string[] HandHolds = [.. Planner.Holds.Except(Labels.Locks)];

    // The plan's walks on the builds their tenants run: one read of each tenant for all of them.
    internal async Task<Plan> Live(Plan plan, BoardSnapshot snapshot, CancellationToken stop)
    {
        var walks = Walks(plan, snapshot.Issues, jobs.Options);
        if (walks.Count == 0) return plan;
        var releases = jobs.Options.WalksReleases ? WorkerPlanner.Released(snapshot, snapshot.Issues, _workers, PlannerOptionsOf(jobs.Options)) : null;
        return HoldWalks(plan, walks, await Tenants.Of(walks, snapshot.Published, snapshot.LastCutAt, DateTimeOffset.UtcNow, stop, releases));
    }

    // The plan holds these walks now, on what their tenants said: a NotLive's clock would only outlast it.
    // A story with a walk still planned (a worker's own command, never read for) keeps its clock.
    internal Plan HoldWalks(Plan plan, IReadOnlyList<(Board.Issue Story, string Worker)> walks, LiveBuilds.Read read)
    {
        var held = Held(plan, walks, read);
        var planned = held.Items.Where(i => i.Kind == WorkKind.Qa).Select(i => i.Story).ToHashSet();
        foreach (var n in read.Said.Where(n => !planned.Contains(n))) _notLive.TryRemove(n, out _);
        return held;
    }

    // The plan's walks whose tenants the pass reads, each with its worker. A worker's own command says by its
    // verdict whether the story is live, and a `no-walk` story closes whatever its tenant runs.
    internal static IReadOnlyList<(Board.Issue Story, string Worker)> Walks(Plan plan, IReadOnlyList<Board.Issue> issues, HarnessOptions o)
    {
        var walks = plan.Items.Where(i => i is { Kind: WorkKind.Qa, Story: not null, Worker: { } w } && o.Workers.TryGetValue(w, out var worker) && worker.Command is null);
        return [.. walks.Join(issues.Where(i => !i.Has(Labels.NoWalk)), w => w.Story!.Value, i => i.Number, (w, i) => (i, w.Worker!))];
    }

    // The plan without the walks that wait for a build, and with the lines that say what each waits for.
    internal static Plan Held(Plan plan, IReadOnlyList<(Board.Issue Story, string Worker)> walks, LiveBuilds.Read read)
    {
        return plan with
        {
            Items = [.. plan.Items.Where(i => !(i is { Kind: WorkKind.Qa, Story: { } n } && read.Held.Contains(n) && walks.Any(w => w.Story.Number == n && w.Worker == i.Worker)))],
            Notes = [.. plan.Notes, .. read.Notes],
            AwaitedBuilds = read.Awaited,
        };
    }

    // A story started from the queue: the tiers that start one, and the release's own build or analysis of a story no PR carries yet.
    // `take-new` off holds them all, the andon's included: it is the operator's switch.
    internal static bool StartsStory(WorkItem item)
    {
        return Capacity.Starting.Contains(item.Tier) || (item.Tier == ReleaseAndon.Tier && item is { Kind: WorkKind.Dev or WorkKind.Analyze, Pr: null });
    }

    IReadOnlyList<string> _andon = [];
    IReadOnlyList<Andon> _lit = [];

    // The releases as the last plan read them, for a Standup's mail; null where no issue is a release.
    StandupPlan? _releases;

    // The andon lights and lifts out loud: nothing else says why the harness runs one product's work only.
    void NoteAndon(IReadOnlyList<Andon> lit)
    {
        var now = lit.Select(a => a.Product).Order().ToList();
        foreach (var product in now.Except(_andon)) log.LogWarning("release andon lit ({Product}): only its fix and cut start until it ships", product);
        foreach (var product in _andon.Except(now)) log.LogWarning("release andon lifted ({Product}): the line runs again", product);
        _andon = now;
        _lit = lit;
    }

    // A lit andon with none of the release's work planned or running, and its red in nobody's hands
    // (Standing), waits on something outside the harness (a hand, a publication). Past this long the
    // line runs behind it (WorkerPlanner's `open`) and it says so once: in the log, and on its red
    // story when its product has no cut running.
    public static readonly TimeSpan AndonStill = TimeSpan.FromMinutes(15);
    // Per red story of an andon that stands still, since when; the ones it was said of; and, per red
    // story of a lit andon a job has locked, the lock as the pass read it.
    readonly Dictionary<int, StandingAndon> _still = [];
    readonly HashSet<int> _stillSaid = [];
    readonly Dictionary<int, HeldLock> _hands = [];

    // Since when the andon that stands still longest does; null while none does.
    public DateTimeOffset? AndonStillSince
    {
        get { lock (_gate) return _still.Count > 0 ? _still.Values.Min(s => s.Since) : null; }
    }

    // The andons that stand still, the one that does longest first.
    public IReadOnlyList<StandingAndon> AndonsStill
    {
        get { lock (_gate) return [.. _still.Values.OrderBy(s => s.Since)]; }
    }

    public IReadOnlyDictionary<int, HeldLock> AndonHands
    {
        get { lock (_gate) return new Dictionary<int, HeldLock>(_hands); }
    }

    DateTimeOffset? StillSinceOf(int story)
    {
        lock (_gate) return _still.TryGetValue(story, out var still) ? still.Since : null;
    }

    // The andons whose stand-still goes past AndonStill on this pass, once for each. Running is what
    // this machine runs, cutting the products whose release job a harness of the fleet runs (Cutting).
    internal IReadOnlyList<Andon> NoteStill(Plan plan, BoardSnapshot snapshot, IReadOnlyList<WorkItem> running, IReadOnlySet<string> cutting, DateTimeOffset now)
    {
        var nothingOfItRuns = !running.Any(OfTheRelease);
        var due = new List<Andon>();
        DateTimeOffset? first = null;
        lock (_gate)
        {
            var before = new Dictionary<int, StandingAndon>(_still);
            _still.Clear();
            _hands.Clear();
            foreach (var a in plan.Andon)
            {
                if (snapshot.LockHolders.TryGetValue(a.Story, out var holder)) _hands[a.Story] = new HeldLock(holder.Machine, holder.Job, holder.At);
            }
            foreach (var a in Standing(plan.Andon, snapshot.LockHolders, running, cutting))
            {
                if (StillSince(before.TryGetValue(a.Story, out var was) ? was.Since : null, plan, nothingOfItRuns, now) is not { } since) continue;
                _still[a.Story] = new StandingAndon(a.Product, a.Story, since);
                if (now - since < AndonStill || !_stillSaid.Add(a.Story)) continue;
                due.Add(a);
                first = first is { } f && f < since ? f : since;
            }
            _stillSaid.IntersectWith(_still.Keys);
        }
        if (first is { } stood)
        {
            log.LogWarning("release andon ({Products}): nothing of it to start and nothing of it running since {Since:HH:mm} UTC, so the line runs behind it — waits for {Waits}",
                string.Join(", ", due.Select(a => a.Product)), stood.UtcDateTime, string.Join("; ", due.Select(a => a.Waits)));
        }
        return due;
    }

    // The analyst's MCP server reaches the read door at PublicUrl, and the door answers a loopback Host alone.
    internal static bool ReadDoorReached(string publicUrl)
    {
        return Uri.TryCreate(publicUrl, UriKind.Absolute, out var u) && ControlGate.Loopback(u.Host);
    }

    readonly HashSet<(int Story, string Sha)> _stuckSaid = [];

    // The open milestones no open release issue wears, asked about with nothing to close: not asked again (ReleasePairs).
    readonly HashSet<int> _stamps = [];

    // What this harness already asked of the pinned repositories for their pins' PRs (PinOffers.Keep).
    readonly HashSet<string> _pinsAsked = [];

    // The words a pass owed a release issue and found said (ReleasePairs.Tell).
    readonly HashSet<string> _told = [];

    // Per release issue in Ready, the stories its scope took since its analysis as this harness last read
    // them, and since when (ReleasePairs.Return).
    readonly Dictionary<int, (string Joined, DateTimeOffset Since)> _joined = [];

    ReleaseRings? _rings;

    // The rings of the releases (ReleaseRings), with what the plan says of each. An Ops that does not answer, or a
    // board that fails one of them, costs the pass nothing.
    async Task<Plan> KeepRings(Plan plan, ReleaseIssues releases, HarnessOptions o, CancellationToken ct)
    {
        if (releases.Rings.Count == 0 || jobs.Rings is not { } rings) return plan;
        _rings ??= new ReleaseRings(board, locks, rings, jobs.Markers, jobs.Repo.Login, jobs.Options, log);
        var notes = await _rings.Keep(releases.Ringed(), new LockHolder(o.Machine, "rings", "Rings", DateTimeOffset.UtcNow, _instance), ct);
        return notes.Count == 0 ? plan : plan with { Notes = [.. plan.Notes, .. notes] };
    }

    // A stuck story is said once in the log for each head it sticks at; every pass's plan notes it.
    List<StuckStory> NoteStuck(Plan plan)
    {
        var fresh = Unsaid(_stuckSaid, plan.Stuck);
        foreach (var s in fresh)
        {
            log.LogWarning("{Note} (head {Sha})", s.Note, s.Sha[..Math.Min(8, s.Sha.Length)]);
        }
        return fresh;
    }

    // A stuck story waits for nobody: it is stalled for the analyst, where a hand was woken, with the wake
    // its verbs are counted by (Jobs.Verbs). The wake is said before the label, so a stalled story always
    // carries its cause, and not said twice since its last lift, a hand's or the harness's own. The stories the board
    // refused are returned, to be woken on a later pass.
    internal static async Task<List<StuckStory>> WakeStuck(IBoard board, Markers markers, Func<CancellationToken, Task<string>> login, IReadOnlyList<StuckStory> stuck, HarnessTexts texts, ILogger log, CancellationToken ct)
    {
        var unwoken = new List<StuckStory>();
        foreach (var s in stuck)
        {
            try
            {
                var since = await board.LastLiftByAnyone(s.Story, ct);
                if (markers.WakeOf(await board.Comments(s.Story, ct), await login(ct), since) != StuckCause)
                {
                    await board.Comment(s.Story, $"{HarnessTexts.Fill(texts.StuckWakes, ("note", s.Note))} {texts.Signature}\n{Markers.Wake(StuckCause)}");
                }
                await board.AddLabels(s.Story, Labels.Stalled);
            }
            catch (ProviderException e)
            {
                log.LogWarning("#{Story} stuck was not stalled for the analyst: {Error}", s.Story, e.Message);
                unwoken.Add(s);
            }
        }
        return unwoken;
    }

    // Says once on each open PR of the crew that names no story what would link it, whichever harness of
    // the fleet gets there first: under a lock named for the PR, its thread read again before it writes.
    // A PR the provider refuses costs neither the pass nor the other PRs: it is tried again on the next.
    internal static async Task SayUnlinked(RepositorySet repos, IStoryLock locks, Markers markers, LockHolder holder, IReadOnlyList<UnlinkedPr> unlinked, string words, ILogger log, CancellationToken ct)
    {
        foreach (var pr in unlinked.Where(p => !p.Said))
        {
            var name = $"unlinked-{pr.Repo.Replace('/', '-')}-{pr.Number}";
            try
            {
                if (!await locks.TryAcquire(name, holder, ct)) continue;
                try
                {
                    var repo = repos.Of(pr.Repo);
                    if (Markers.UnlinkedPrSaid(markers.Bodies(await repo.Thread(pr.Number, ct), await repo.Login(ct)))) continue;
                    await repo.Comment(pr.Number, $"{words}\n{Markers.UnlinkedPr}");
                    log.LogInformation("{Repo} PR #{Pr}: names no story — said on it", pr.Repo, pr.Number);
                }
                finally
                {
                    await locks.Release(name, holder, ct);
                }
            }
            catch (ProviderException e)
            {
                log.LogWarning("{Repo} PR #{Pr} names no story and was not told so: {Error}", pr.Repo, pr.Number, e.Message);
            }
        }
    }

    // The cause a story that stands where no worker plans it wakes the analyst with.
    public const string StuckCause = "stuck";

    // The stuck stories not yet said at their head; one no longer stuck is forgotten, so it is said
    // again if it sticks again.
    internal static List<StuckStory> Unsaid(HashSet<(int Story, string Sha)> said, IReadOnlyList<StuckStory> stuck)
    {
        said.IntersectWith(stuck.Select(s => (s.Story, s.Sha)));
        return stuck.Where(s => said.Add((s.Story, s.Sha))).ToList();
    }

    // The release's own work, for the stand-still: main's gate is the release's while an andon is lit,
    // and every merge of the line moves main, so its gate is no sign that the release itself moves.
    internal static bool OfTheRelease(WorkItem item)
    {
        return item.Tier == ReleaseAndon.Tier && item.Kind != WorkKind.Main;
    }

    internal static DateTimeOffset? StillSince(DateTimeOffset? since, Plan plan, bool nothingOfItRuns, DateTimeOffset now)
    {
        return plan.Andon.Count > 0 && !plan.Items.Any(OfTheRelease) && nothingOfItRuns ? since ?? now : null;
    }

    // The andons whose red is in nobody's hands: no machine holds the red story's lock, and no release
    // job of the product runs here or on the fleet. The release job that finds a red works it to its
    // cut as the job it started as, under its own tier and with no story of its own; another machine's
    // shows here as the red story's lock, which it holds from the red's first step to its cut, or as
    // its cut's claim while its suite still runs.
    internal static IReadOnlyList<Andon> Standing(IReadOnlyList<Andon> lit, IReadOnlyDictionary<int, LockHolder> locks, IReadOnlyList<WorkItem> running, IReadOnlySet<string> cutting)
    {
        return lit.Where(a => !locks.ContainsKey(a.Story) && !cutting.Contains(a.Product.ToLowerInvariant())
            && !running.Any(r => r.Kind == WorkKind.Release && string.Equals(r.Product, a.Product, StringComparison.OrdinalIgnoreCase))).ToList();
    }

    // The products, lowercase, whose release job a harness of the fleet runs now: its claim along the
    // main it cuts, a rehearsal's included.
    internal static IReadOnlySet<string> Cutting(IReadOnlyList<Worker> workers, IReadOnlyList<StatusMark> home, IReadOnlyDictionary<string, IReadOnlyList<StatusMark>> foreign, DateTimeOffset now)
    {
        return workers.Where(w => w.Kind == WorkKind.Release && w.Options.Product is not null)
            .Where(w => CutHeld(w.Options.Repository is { } r && foreign.TryGetValue(r, out var f) ? f : home, w.Options.Product!.ToLowerInvariant(), DateTimeOffset.MinValue, now))
            .Select(w => w.Options.Product!.ToLowerInvariant()).ToHashSet();
    }

    // Said once on each red story of a stand-still, where a person looks: not while the product's cut
    // runs on the code host (a publication is nobody's to unblock), nor when the story's last word
    // already says it (a harness that restarted says nothing twice).
    internal async Task SayStill(Plan plan, BoardSnapshot snapshot, HarnessOptions o, CancellationToken ct)
    {
        try
        {
            var login = await jobs.Repo.Login(ct);
            foreach (var a in plan.Andon)
            {
                var cut = _workers.FirstOrDefault(w => w.Kind == WorkKind.Release && string.Equals(w.Options.Product, a.Product, StringComparison.OrdinalIgnoreCase))?.Options.ReleaseKey;
                if (cut is not null && snapshot.Flight.ReleaseWorkflows.Contains(cut)) continue;
                if (jobs.Markers.InARow(await board.Comments(a.Story, ct), Markers.AndonStill, login) > 0) continue;
                var said = HarnessTexts.Fill(o.Texts.AndonStill, ("product", a.Product), ("since", $"{StillSinceOf(a.Story):HH:mm}"), ("waits", a.Waits));
                await board.Comment(a.Story, $"{said} {o.Texts.Signature}\n{Markers.AndonStill}");
            }
        }
        catch (ProviderException e)
        {
            log.LogWarning("the standing andon was not said on its story: {Error}", e.Message);
        }
    }

    internal bool BackedOff(WorkItem item)
    {
        return Holds(BackoffKey(item)) || WorkerKey(item) is { } worker && Holds(worker);
    }

    bool Holds(string key)
    {
        if (!_backoff.TryGetValue(key, out var until)) return false;
        if (until > DateTimeOffset.UtcNow) return true;
        _backoff.TryRemove(key, out _);
        return false;
    }

    // A machine fault backs off the worker that met it on this machine, whatever story it takes next.
    static string? WorkerKey(WorkItem item)
    {
        return item.Worker is { } name ? $"worker:{name}" : null;
    }

    // A story's work backs off as one; work with no story (a release, main's gate, a QA drain) by
    // its kind and product, or a broken cut would be tried again every pass.
    static string BackoffKey(WorkItem item)
    {
        return item.Story is { } n ? StoryKey(n) : item is { Kind: WorkKind.Gate, Pr: { } pr } ? $"pr:{pr}" : $"{item.Kind}:{item.Product ?? item.Workflow}";
    }

    static string StoryKey(int story)
    {
        return $"#{story}";
    }

    // An item's wait runs from the first pass that planned it; one the board stopped planning starts over.
    void Planned(IReadOnlyList<WorkItem> items, DateTimeOffset now)
    {
        var keys = items.Select(PlannedKey).ToHashSet();
        foreach (var key in keys) _planned.TryAdd(key, now);
        foreach (var key in _planned.Keys.Where(k => !keys.Contains(k)).ToList()) _planned.TryRemove(key, out _);
    }

    static string PlannedKey(WorkItem item)
    {
        return $"{item.Kind}:{item.Story}:{item.Pr}:{item.Product ?? item.Workflow}";
    }

    // What the start line says of the gate: whether this machine runs any, and whether one judges the default repository.
    internal static string GateLine(HarnessOptions o)
    {
        return $"gate: runs {(o.RunsGate ? "on" : "off")}, judges {o.DefaultRepository.Name} {(o.Gate ? "on" : "off")}";
    }

    // The commit the harness was built from (the SDK stamps it after the version's `+`).
    static string? Version()
    {
        var info = System.Reflection.CustomAttributeExtensions.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(typeof(HarnessLoop).Assembly)?.InformationalVersion;
        return info?.IndexOf('+') is { } plus and >= 0 ? info[(plus + 1)..][..Math.Min(7, info.Length - plus - 1)] : null;
    }

    // How long another harness's pending gate mark keeps its head from a second gate: the gate's own cut (twice its Minutes, as
    // MainGateJob.Timeout) plus the wait for a build turn; past it, a mark a dead harness left pending holds nothing.
    internal static TimeSpan PendingGate(int minutes)
    {
        return TimeSpan.FromMinutes(minutes * 2) + TimeSpan.FromHours(1);
    }

    // The head main's gate has judged, or is judging on some harness. A verdict, green or red, is the
    // fleet's: whichever harness gave it, no other gates that head. What a red found is on the red-main
    // story, read where a PR's gate tells main's red from its own (MainGateJob.RedAt).
    internal static string? MainGatedOf(IReadOnlyList<StatusMark> marks, DateTimeOffset now, TimeSpan pendingFor)
    {
        if (StatusMark.NewestOrPending(marks, Markers.GateContext) is not { } gated) return null;
        if (gated.Pending) return now - gated.At < pendingFor ? gated.Sha : null;
        return gated.Sha;
    }

    // The longest any Main worker's gate may run, as another harness's pending mark must outlast it.
    internal static TimeSpan MainPendingFor(IReadOnlyList<Worker> workers)
    {
        return workers.Where(w => w.Kind == WorkKind.Main)
            .Select(w => PendingGate(w.Options.Minutes ?? w.Type.Minutes))
            .DefaultIfEmpty(TimeSpan.Zero).Max();
    }

    // A turn is dead past the longest step any worker runs, with a margin for the job's own wind-down.
    internal static TimeSpan TurnAge(IReadOnlyList<Worker> workers)
    {
        // A main gate holds its turn for twice its step's minutes.
        var longest = workers.Select(w => (w.Options.Minutes ?? w.Type.Minutes) * (w.Kind == WorkKind.Main ? 2 : 1)).DefaultIfEmpty(0).Max();
        return TimeSpan.FromMinutes(longest + 10);
    }

    async Task<Pass> RunPass(HarnessOptions o, CancellationToken stop)
    {
        var started = DateTimeOffset.UtcNow;
        var call = PassCall.Planning;
        BoardView? seen = null;
        try
        {
            await LiftSharedPause();
            var workers = _workers;
            // A running job's turn is as old as the minutes it started with allow, whatever its worker's say now.
            var age = _running.Values.Select(r => LimitOf(r.Item) + TimeSpan.FromMinutes(10)).Append(TurnAge(Known)).Max();
            if (leases.Sweep(age) is var dead and > 0) log.LogWarning("{Dead} build turn(s) older than the longest step went back to the line", dead);
            if (OperatingSystem.IsLinux() && leases.SweepDead(pid => Directory.Exists($"/proc/{pid}")) is var gone and > 0)
            {
                log.LogWarning("{Gone} build turn(s) whose process is gone went back to the line", gone);
            }
            call = PassCall.Statuses;
            var marks = await jobs.Repo.Statuses(ct: stop);
            call = PassCall.Stories;
            var read = await reader.Read(OwnFlight(), stop);
            await SayOrphans(read, stop);
            var unjudged = await reader.ReadUnjudged(read.Issues, marks, stop);
            call = PassCall.Planning;
            var (rehearsals, rehearsalNotes) = DueRehearsals(workers, marks, history.Jobs(), DateTimeOffset.UtcNow);
            var foreign = await ForeignMarks(stop);
            var (due, cutNotes) = DueReleases(workers, marks, foreign, DateTimeOffset.UtcNow);
            var snapshot = read with
            {
                DueRehearsals = rehearsals,
                RehearsalNotes = rehearsalNotes,
                DueReleases = due,
                ReleaseNotes = cutNotes,
                ReleaseHolds = ReleaseHolds(workers, marks, read.MainSha),
                DueWatches = DueWatches(DateTimeOffset.UtcNow),
                DueScheduled = DueScheduled(marks, DateTimeOffset.UtcNow),
                MainGated = MainGatedOf(marks, DateTimeOffset.UtcNow, MainPendingFor(workers)),
                LastQaAt = StatusMark.LastAt(marks, Markers.QaContext),
                UnjudgedFixes = unjudged,
            };
            seen = BoardViews.Of(snapshot);
            var reading = jobs.Pressure.Read();
            var limits = new Limits(o.Agents, o.Pressure.Turns(o.Builds, o.BuildNodes, leases.Held, reading), o.Browsers);
            limits = limits with { Stories = limits.Builds * o.StoriesPerTurn };
            leases.Limit = limits.Builds;
            var conditions = workers.SelectMany(w => w.Options.When.Use.Select(u => o.Conditions[u]).Append(w.Options.When));
            var down = await Down(conditions.SelectMany(c => c.Reachable).Distinct(), stop);
            if (down.Count > 0) log.LogWarning("{Down} not answering: the workers that need it wait", string.Join(", ", down));
            var (plan, saturated) = Saturated(WorkerPlanner.Make(snapshot, workers, PlannerOptionsOf(o), (w, item) => May(w, item, o, down)), reading, o.Pressure);
            if (limits.Builds < o.Builds) plan = plan with { Notes = [.. plan.Notes, $"memory holds {limits.Builds} of {o.Builds} build turns here"] };
            plan = await Live(plan, snapshot, stop);
            _stalled = snapshot.Issues.Count(i => i.Has(Labels.Stalled));
            Unsettle(snapshot.Issues);
            Planned(plan.Items, started);
            Unwalked(snapshot.Issues);
            var runnable = plan.Items.Where(i => !BackedOff(i) && !WalksLater(i) && !WalkedSinceCut(i, BroughtAt(i, snapshot)) && !Settled(i, snapshot.Issues) && (TakeNew || !StartsStory(i)));
            var runningItems = _running.Values.Select(r => r.Item).ToList();
            if (plan.Items.Any(i => HeldBySuite(i, runningItems, Known)))
            {
                runnable = runnable.Where(i => !HeldBySuite(i, runningItems, Known));
                plan = plan with { Notes = [.. plan.Notes, GatesElsewhere] };
            }
            NoteAndon(plan.Andon);
            _releases = PlannerOptionsOf(o) is { ReleaseLabel: not null } releasing ? new StandupPlan(WorkerPlanner.Released(snapshot, snapshot.Issues, workers, releasing), snapshot.Issues, plan.Notes) : null;
            var stuck = NoteStuck(plan);
            var stood = NoteStill(plan, snapshot, runningItems, Cutting(workers, marks, foreign, DateTimeOffset.UtcNow), started);
            // Past the agent's quota wall only the agents stop: gates, builds and releases go on.
            if (AgentsOffUntil is not null) limits = limits with { Agents = 0 };
            // A restart's drain still takes what ends before the jobs it waits for; any other pause takes nothing.
            var drainBy = Draining;
            StopIfDrained();
            if (drainBy is { } by) runnable = runnable.Where(i => DrainTakes(DateTimeOffset.UtcNow, LimitOf(i), by));
            var open = Paused is null || drainBy is not null;
            var building = Building();
            var unserved = new List<WorkItem>();
            var take = open && !saturated ? Capacity.Pick(runnable, InUse(), limits, WorkerMax(), RunningByWorker(), building, unserved) : [];
            plan = Unserved(plan, unserved, building + take.Count(i => i.Kind == WorkKind.Dev), limits);
            var ahead = BesideSuite(take, Known);
            var (placed, held) = await Place([.. ahead, .. take.Except(ahead)], workspace.Free(), Usable(Browsers, o.Mode == HarnessMode.Live, stop));
            take = placed;
            foreach (var (item, slots) in held)
            {
                plan = plan with { Notes = [.. plan.Notes, $"#{item.Story}: no free slot whose browser launches (slot {string.Join(", ", slots)} failed its check) — no build round starts"] };
            }
            var startedNow = new List<(WorkItem Item, string Id)>();
            if (o.Mode == HarnessMode.Live)
            {
                call = PassCall.Locks;
                await SweepLocks(stop);
                await SweepCutLocks(stop);
                call = PassCall.Closed;
                await SweepClosed(stop);
                call = PassCall.Chores;
                var dropped = await BoardChores.Do(board, ChoresToDo(plan, take.Where(i => !IsGate(i)).ToList()), BoardChores.ReadOf(snapshot.Issues), reader.OpenPrOf, o.Texts, log, stop);
                if (stood.Count > 0) await SayStill(plan with { Andon = stood }, snapshot, o, stop);
                _stuckSaid.ExceptWith((await WakeStuck(board, jobs.Markers, jobs.Repo.Login, stuck, o.Texts, log, stop)).Select(w => (w.Story, w.Sha)));
                await SayUnlinked(jobs.Repos, locks, jobs.Markers, new LockHolder(o.Machine, "unlinked", "Unlinked", DateTimeOffset.UtcNow, _instance), snapshot.Unlinked,
                    $"{HarnessTexts.Fill(o.Texts.UnlinkedPr, ("links", LinksOf(o)))} {o.Texts.Signature}", log, stop);
                if (o.Gate)
                {
                    await PinOffers.Keep(jobs.Repos, locks, new LockHolder(o.Machine, PinOffers.Lock, "Pins", DateTimeOffset.UtcNow, _instance), snapshot.Bumps, snapshot.PinOrphans, snapshot.Issues,
                        ReleaseAndon.Stories(snapshot.Issues, plan.Andon, PlannerOptionsOf(o)), _pinsAsked, o.Texts, jobs.Names.Key, log, stop);
                }
                if (PlannerOptionsOf(o) is { ReleaseLabel: { } releases } asking)
                {
                    var pairs = WorkerPlanner.Released(snapshot, snapshot.Issues, workers, asking);
                    await ReleasePairs.Refuse(board, locks, new LockHolder(o.Machine, "releases", "Releases", DateTimeOffset.UtcNow, _instance), jobs.Markers, jobs.Repo.Login, pairs.Refusals(), o.Texts, log, stop);
                    await ReleasePairs.Tell(board, locks, new LockHolder(o.Machine, "releases", "Releases", DateTimeOffset.UtcNow, _instance), jobs.Markers, jobs.Repo.Login, pairs.Words(o.Texts), o.Texts, _told, log, stop);
                    await ReleasePairs.Return(board, locks, new LockHolder(o.Machine, "releases", "Releases", DateTimeOffset.UtcNow, _instance), jobs.Markers, jobs.Repo.Login, pairs.Regrown(), o.Texts, _joined, DateTimeOffset.UtcNow, log, stop);
                    await ReleasePairs.Start(board, pairs.Unstarted(), log, stop);
                    await ReleasePairs.Keep(board, locks, new LockHolder(o.Machine, "milestones", "Milestones", DateTimeOffset.UtcNow, _instance), pairs.Unfiled(),
                        pairs.MilestonesOf(plan.Chores.Where(c => c.Kind == ChoreKind.Close).Select(c => c.Story)), releases, _stamps, log, stop,
                        columnless: pairs.Columnless(), unlabelled: pairs.Unlabelled(), published: async (release, ct) => await ReleaseIssues.SaysPublished(board, release, jobs.Markers, await jobs.Repo.Login(ct), ct));
                    plan = await KeepRings(plan, pairs, o, stop);
                }
                call = PassCall.Start;
                if (open)
                {
                    await StartAsked(startedNow, stop);
                    var aside = await StartEach(take, Known, () => [.. startedNow.Select(s => s.Item), .. _running.Values.Select(r => r.Item)], async item =>
                    {
                        if (IsGate(item) && StartingChores(plan, item).Where(c => !dropped.Contains(c.Story)).ToList() is { Count: > 0 } chores)
                        {
                            await BoardChores.Do(board, chores, BoardChores.ReadOf(snapshot.Issues), reader.OpenPrOf, o.Texts, log, stop);
                        }
                        if (await Start(item, stop) is { } id) startedNow.Add((item, id));
                    }, () => SharedPaused);
                    if (aside.Count > 0)
                    {
                        take = take.Except(aside).ToList();
                        if (!plan.Notes.Contains(GatesElsewhere)) plan = plan with { Notes = [.. plan.Notes, GatesElsewhere] };
                    }
                }
            }
            Browsers.ReportMachine();
            var took = DateTimeOffset.UtcNow - started;
            log.LogInformation("pass: {Items} planned, {Take} fit, {Started} started, {Running} running, {Took:F1}s",
                plan.Items.Count, take.Count, startedNow.Count, _running.Count, took.TotalSeconds);
            metrics.Passed(failed: false);
            return new Pass(started, took, plan, take, startedNow.Select(s => $"{s.Item} [{s.Id}]").ToList(), null) { Board = seen };
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            if (e is ProviderException { RetryAfter: { } after })
            {
                lock (_gate) _limitedUntil = LaterWall(_limitedUntil, DateTimeOffset.UtcNow + LimitHold(after));
            }
            return Failed(log, metrics, e, call, started) with { Board = seen };
        }
    }

    // The analysts' reruns and cuts (Jobs.Verbs), started on the passes after their analysis let go of the
    // story: one still refused past AskedFor is dropped, said in the log.
    readonly ConcurrentQueue<(WorkItem Item, DateTimeOffset At)> _asked = new();

    internal static readonly TimeSpan AskedFor = TimeSpan.FromHours(1);

    public Task<string?> Rerun(WorkItem item, CancellationToken ct = default)
    {
        if (!_workers.Any(w => w.Kind == item.Kind)) return Task.FromResult<string?>($"no worker on {options.Value.Machine} runs {item.Kind}");
        _asked.Enqueue((item, DateTimeOffset.UtcNow));
        Wake();
        return Task.FromResult<string?>(null);
    }

    public Task<string?> Cut(string product, CancellationToken ct = default)
    {
        if (!_workers.Any(w => w.Kind == WorkKind.Release && string.Equals(w.Options.Product, product, StringComparison.OrdinalIgnoreCase)))
        {
            return Task.FromResult<string?>($"no worker on {options.Value.Machine} cuts {product}");
        }
        _asked.Enqueue((new WorkItem(WorkKind.Release, null, null, "manual", "the analyst's cut", ProductName: product), DateTimeOffset.UtcNow));
        Wake();
        return Task.FromResult<string?>(null);
    }

    // Only this machine's own lock is known to be no job's: another machine's is its sweep's (SweepCutLocks). The record
    // of a ring is a pass's while some product has a `Ring`; with none no pass reads it, and it is let go whoever wrote it.
    public async Task<(string? Refused, string? Left)> Unlock(string name, CancellationToken ct = default)
    {
        var named = await locks.Named(ct);
        if (!named.TryGetValue(name, out var h)) return ($"no lock is named `{name}`", null);
        var record = ReleaseRings.IsRecord(name);
        if (record && options.Value.WalksReleases) return ($"`{name}` is no job's: it is the record of a release's ring, which goes with the ring", null);
        if (!record && h.Machine != options.Value.Machine) return ($"`{name}` is held by {h.Machine}, whose own sweep releases it", null);
        if (_cutting.ContainsKey(name) || _running.Values.Any(r => CutOf(r.Item) == name || name == ReleaseJob.TurnLock && r.Item.Kind == WorkKind.Release)) return ($"`{name}`'s job still runs", null);
        if (!await locks.Release(name, h, ct)) return ($"`{name}` changed hands while it was read", null);
        log.LogWarning("{Lock}: lock released — the analyst's unlock", name);
        return (null, ReleaseRings.Recorded(name) is var (product, release) ? $"It was the record of the ring of {product}'s release #{release}, which may still be living in Ops: nothing removes it from here on but a hand there." : null);
    }

    async Task StartAsked(List<(WorkItem Item, string Id)> started, CancellationToken ct)
    {
        var again = new List<(WorkItem, DateTimeOffset)>();
        while (_asked.TryDequeue(out var asked))
        {
            string? id = null;
            var item = asked.Item;
            try
            {
                item = Assigned(item);
                id = await Force(item, ct);
            }
            // InvalidOperationException: its worker was turned off since it was asked.
            catch (Exception e) when (e is BusinessException or InvalidOperationException)
            {
                log.LogInformation("{Item}: the analyst's ask waits — {Why}", asked.Item, e.Message);
            }
            if (id is not null) started.Add((item, id));
            else if (DateTimeOffset.UtcNow - asked.At < AskedFor) again.Add(asked);
            else log.LogWarning("{Item}: the analyst's ask dropped — not started within {Hours} h", asked.Item, AskedFor.TotalHours);
        }
        foreach (var a in again) _asked.Enqueue(a);
    }

    // A machine the kernel reports saturated starts no new job of any kind, and the plan says why;
    // the jobs running go on.
    internal static (Plan Plan, bool Held) Saturated(Plan plan, PressureReading? reading, PressureOptions o)
    {
        if (o.Saturated(reading) is not { } why) return (plan, false);
        return (plan with { Notes = [.. plan.Notes, $"machine saturated ({why}) — no new job starts"] }, true);
    }

    // The plan says when the building stories, those this pass takes included, are as many as the machine's build
    // turns serve, and the first story that waits for it.
    internal static Plan Unserved(Plan plan, IReadOnlyList<WorkItem> held, int building, Limits limits)
    {
        if (held.Count == 0) return plan;
        return plan with { Notes = [.. plan.Notes, $"{building} building stories here, and its {limits.Builds} build turn(s) serve {limits.Stories} at most: no new story starts — #{held[0].Story} would be next"] };
    }

    // A machine whose suite runs starts no gate, a PR's or main's: a gate is granted no build
    // turn while a suite holds or awaits one (BuildLeases), so one started here would wait the whole
    // suite out holding its story's lock and a slot, while a machine with no suite gates it at once.
    // The gate stays in the plan for those machines. A suite job is a release whose worker runs a
    // suite, a command or the integration check (ReleaseJob.HasSuite, the step that takes
    // BuildTurn.Suite), or a pin's gate that runs every browser suite (WorkItem.Suites); a cut that
    // only presses a workflow ends in seconds and holds nothing back.
    internal const string GatesElsewhere = "a suite holds the build turns here — gates go to another machine";

    internal static bool HeldBySuite(WorkItem item, IEnumerable<WorkItem> beside, IReadOnlyList<Worker> workers)
    {
        return IsGate(item) && beside.Any(b => !ReferenceEquals(b, item) && RunsSuite(b, workers));
    }

    static bool IsGate(WorkItem item)
    {
        return item.Kind is WorkKind.Gate or WorkKind.Main;
    }

    // Starts what a pass took, the suites before the gates they would hold: a gate is set aside only for
    // a suite that runs or started (beside, read at each turn), so one refused at its start leaves the
    // gates, the next pin's among them, to start. Returns the gates set aside.
    internal static async Task<IReadOnlyList<WorkItem>> StartEach(IReadOnlyList<WorkItem> take, IReadOnlyList<Worker> workers,
        Func<IReadOnlyList<WorkItem>> beside, Func<WorkItem, Task> start, Func<bool> stopped)
    {
        var left = take.ToList();
        var aside = new List<WorkItem>();
        while (true)
        {
            var running = beside();
            aside.AddRange(left.Where(i => HeldBySuite(i, running, workers)));
            left.RemoveAll(aside.Contains);
            if (stopped() || BesideSuite(left, workers) is not [var next, ..]) return aside;
            left.Remove(next);
            await start(next);
        }
    }

    // What of a take goes ahead, as if its suite starts. Two pin gates are each a gate and a suite, so
    // they would hold each other and neither would ever start: one suite stays, a release's before a pin
    // gate's, else the first pin gate taken.
    internal static IReadOnlyList<WorkItem> BesideSuite(IReadOnlyList<WorkItem> take, IReadOnlyList<Worker> workers)
    {
        var suites = take.Where(i => RunsSuite(i, workers)).ToList();
        if ((suites.FirstOrDefault(i => !IsGate(i)) ?? suites.FirstOrDefault()) is not { } suite) return take;
        return take.Where(i => ReferenceEquals(i, suite) || !HeldBySuite(i, [suite], workers)).ToList();
    }

    internal static bool RunsSuite(WorkItem item, IReadOnlyList<Worker> workers)
    {
        if (item is { Kind: WorkKind.Gate, Suites: true }) return true;
        return item.Kind == WorkKind.Release
            && workers.FirstOrDefault(w => w.Name == item.Worker)?.Options is { } o
            && (o.Command is not null || o.Suite is not null || o.Integration);
    }

    // The Starting chores of the items that fit this pass: an item not started (paused, over capacity,
    // backed off, inside the quota wall) leaves its story as it stands.
    internal static IReadOnlyList<Chore> ChoresToDo(Plan plan, IReadOnlyList<WorkItem> take)
    {
        var starts = take.Where(i => i.Story is not null).Select(i => (i.Story!.Value, i.Worker)).ToHashSet();
        return plan.Chores.Where(c => !WorkerPlanner.IsStarting(c) || starts.Any(s => s.Value == c.Story && c.Why.StartsWith($"{s.Worker}: ", StringComparison.Ordinal))).ToList();
    }

    // A gate's own, done at its turn: one set aside for a suite leaves its story as it stands.
    static IEnumerable<Chore> StartingChores(Plan plan, WorkItem item)
    {
        return ChoresToDo(plan, [item]).Where(WorkerPlanner.IsStarting);
    }

    // The wait a wake ends: the idle poll, or the busy floor while jobs run.
    internal static TimeSpan NextWait(bool idle, HarnessOptions o)
    {
        return TimeSpan.FromSeconds(idle || o.Mode == HarnessMode.Debug ? o.IdlePollSeconds : o.BusyFloorSeconds);
    }

    // How long a limit holds the passes, or a limited job's item: what it asked, between the floor and the ceiling.
    internal static TimeSpan LimitHold(TimeSpan asked)
    {
        return asked < MinLimitBackoff ? MinLimitBackoff : asked < MaxLimitBackoff ? asked : MaxLimitBackoff;
    }

    // What is left of a limit's hold on the passes; a wake does not end it.
    internal static TimeSpan? HeldFor(DateTimeOffset? until, DateTimeOffset now)
    {
        return until is { } u && u > now ? u - now : null;
    }

    // How long an item whose job ended on the provider waits, or null when the ending is a break: a
    // limit, with its wait or none named (GitHubClient.Limit), held as a limited pass is, or a 5xx or its
    // like in a 2xx, a call nothing answered in time or one whose connection was lost, or a seat its
    // agent's API ended, the provider's own failure, as long as a break. A bare 403 or a 404 is an answer.
    internal static TimeSpan? ProviderWait(Exception e)
    {
        return e switch
        {
            ProviderException { RetryAfter: { } after } => LimitHold(after),
            ProviderException { Status: >= 500 } or ProviderException { Unavailable: true } or ProviderTimeoutException or ProviderTransportException or AgentApiException => Backoff,
            _ => null,
        };
    }

    // The call it failed on, without the provider's body: `rate limited — 403 GET …/pulls/287/files, retry in 42m`.
    internal static string ProviderOutcome(ProviderException e)
    {
        var call = e.Message.Split(": ", 2)[0];
        if (e.RetryAfter is not { } asked) return $"provider failed — {call}";
        // A limit that named no wait is held for the floor, and says so.
        var after = asked < MinLimitBackoff ? MinLimitBackoff : asked;
        return $"rate limited — {call}, retry in {Math.Ceiling(after.TotalMinutes):F0}m";
    }

    // A failed read starts nothing: a half board reads as an empty queue. A failure with no status (a
    // request that timed out or lost its connection, or a fault in the pass's own planning) logs the
    // bare template with the pass's phase beside it, which bounds where to look. What the provider answered rides
    // the record as numbers and enums, the only kinds the log scrubber lets through: the call, the
    // status, the calls left, and what a 2xx that failed named (ProviderException.Answered) beside
    // the template, which stays as it is so the watch's grouping of the record does not move. The
    // body stays in the exception's message, which reaches the console and never the log store.
    internal const string FailedBare = "pass failed — nothing started";

    internal const string FailedAnswered = "pass failed — nothing started: {ProviderCall} answered {ProviderStatus}, {RateLimitRemaining} calls left";

    // The record's state lists the template's values, then the answer's fields it does not name, then
    // the template last, where the providers read the body from: the fields ride beside the template
    // without moving it. The console's line writes the named values in, a null as `(null)`.
    static string FailedLine(KeyValuePair<string, object?>[] record)
    {
        var line = FailedAnswered;
        foreach (var (key, value) in record)
        {
            var text = Convert.ToString(value, CultureInfo.InvariantCulture);
            line = line.Replace($"{{{key}}}", string.IsNullOrEmpty(text) ? "(null)" : text, StringComparison.Ordinal);
        }
        return line;
    }

    internal const string BrokeTemplate = "{Item} failed";

    // A job's break: what a provider answered rides its record as a failed pass's does, beside the
    // template, which the watch groups by and which stays as it is.
    internal static void LogBreak(ILogger log, Exception e, WorkItem item)
    {
        if (e is not ProviderException { Status: { } status } provider)
        {
            log.LogError(e, BrokeTemplate, item);
            return;
        }
        KeyValuePair<string, object?>[] values =
        [
            new("Item", item),
            new("ProviderStatus", status),
            new("RateLimitRemaining", provider.RateLimitRemaining),
            .. provider.Answered.Select(a => new KeyValuePair<string, object?>(a.Key, a.Value)),
            new("{OriginalFormat}", BrokeTemplate),
        ];
        log.Log(LogLevel.Error, default, values, e, (_, _) => $"{item} failed");
    }

    internal static Pass Failed(ILogger log, HarnessMetrics metrics, Exception e, PassCall call, DateTimeOffset started)
    {
        if (e is ProviderException { Status: { } status } provider)
        {
            KeyValuePair<string, object?>[] values =
            [
                new("ProviderCall", call),
                new("ProviderStatus", status),
                new("RateLimitRemaining", provider.RateLimitRemaining),
                .. provider.Answered.Select(a => new KeyValuePair<string, object?>(a.Key, a.Value)),
                new("{OriginalFormat}", FailedAnswered),
            ];
            log.Log(LogLevel.Error, default, values, e, (record, _) => FailedLine(record));
            metrics.Passed(failed: true, status);
        }
        else
        {
            KeyValuePair<string, object?>[] values = [new("ProviderCall", call), new("{OriginalFormat}", FailedBare)];
            log.Log(LogLevel.Error, default, values, e, (_, _) => FailedBare);
            metrics.Passed(failed: true);
        }
        return new Pass(started, DateTimeOffset.UtcNow - started, null, [], [], e.Message);
    }

    // The required endpoints that refuse a connection within a few seconds.
    internal static async Task<List<string>> Down(IEnumerable<string> endpoints, CancellationToken ct)
    {
        var down = new List<string>();
        foreach (var endpoint in endpoints)
        {
            var at = endpoint.LastIndexOf(':');
            try
            {
                using var tcp = new System.Net.Sockets.TcpClient();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                await tcp.ConnectAsync(endpoint[..at], int.Parse(endpoint[(at + 1)..]), timeout.Token);
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                down.Add(endpoint);
            }
        }
        return down;
    }

    IReadOnlyList<Worker> Known => [.. _workers, .. _everEnabled.Values.Where(e => !_workers.Any(w => w.Name == e.Name))];

    // The settings changed under a running Harness (OpsSettings): what was taken from them at the start is
    // taken again, and the next pass plans with it. What runs goes on: a job keeps the worker it started
    // with (JobContext.Pin), a build turn held stays held, and the slots only grow.
    public void Reconfigure()
    {
        lock (_reconfiguring)
        {
            var o = options.Value;
            var before = _workers;
            foreach (var w in before) _everEnabled[w.Name] = w;
            var workers = Worker.Compile(o);
            var late = workers.Where(w => w.Options.Setup is not null && !before.Any(b => b.Name == w.Name)).ToList();
            foreach (var w in late) _unready[w.Name] = true;
            jobs.Grow(o.MostLanes);
            load.Cover(o.LoadWindow);
            // The memory bound is the pass's to read (RunPass); a lower setting needs no pass to hold.
            leases.Limit = Math.Min(leases.Limit, o.Builds);
            _workers = workers;
            if (late.Count > 0) _lateSetup = LateSetup(_lateSetup, late);
        }
        lock (_gate)
        {
            TakeOpsTakeNew(options.Value);
            Persist();
        }
        Wake();
    }

    // The Setup of the workers turned on after the start, off the pass: they alone wait for it.
    async Task LateSetup(Task before, IReadOnlyList<Worker> workers)
    {
        await before;
        await Task.Yield();
        try
        {
            await SetUp(workers, _setupStop.Token);
        }
        catch (OperationCanceledException) when (_setupStop.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            foreach (var w in workers) _unready[w.Name] = false;
            log.LogError(e, "setup of {Workers} failed, they take no job until the next start", string.Join(", ", workers.Select(w => w.Name)));
        }
        Wake();
    }

    internal Task<IReadOnlyCollection<string>> SetUp(CancellationToken ct = default)
    {
        return SetUp(_workers, ct);
    }

    // Each worker's Setup, a command once however many workers name it. A failure is the worker's
    // alone: until the next start, or until it is turned off and on again, it is planned as a worker
    // whose When does not hold. One the stop ends is cancelled, never failed.
    async Task<IReadOnlyCollection<string>> SetUp(IReadOnlyList<Worker> workers, CancellationToken ct)
    {
        await _settingUp.WaitAsync(ct);
        try
        {
            return await SetUpEach(workers, ct);
        }
        finally
        {
            _settingUp.Release();
        }
    }

    // Holding _settingUp.
    async Task<IReadOnlyCollection<string>> SetUpEach(IReadOnlyList<Worker> workers, CancellationToken ct)
    {
        var o = options.Value;
        foreach (var same in workers.Where(w => w.Options.Setup is not null).GroupBy(w => w.Options.Setup!.ToString()))
        {
            if (_setUp.Contains(same.Key))
            {
                foreach (var w in same) _unready.TryRemove(w.Name, out _);
                continue;
            }
            var command = same.First().Options.Setup!;
            string? failure;
            try
            {
                Directory.CreateDirectory(o.WorkRoot);
                var (file, args) = Commands.Line(command, [], o.Bash, o.PowerShell);
                var r = await Shell.Run(file, args, o.WorkRoot, timeout: SetupTimeout, ct: ct);
                // A host's stop signals the whole unit at once: the command can die of it (exit 143)
                // before the token is cancelled, and that is the stop's, not a failed setup.
                ct.ThrowIfCancellationRequested();
                var said = r.Output.Trim();
                failure = r.TimedOut ? "timed out" : r.ExitCode != 0 ? $"exit {r.ExitCode}: {said[^Math.Min(said.Length, 2000)..]}" : null;
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
            {
                failure = e.Message;
            }
            var names = string.Join(", ", same.Select(w => w.Name));
            if (failure is null)
            {
                _setUp.Add(same.Key);
                foreach (var w in same) _unready.TryRemove(w.Name, out _);
                log.LogInformation("setup of {Workers} done: {Command}", names, command);
                continue;
            }
            foreach (var w in same) _unready[w.Name] = false;
            log.LogError("setup of {Workers} failed, they take no job until the next start — {Command}: {Failure}", names, command, failure);
        }
        return [.. _unready.Keys];
    }

    // Whether the plan may start a worker's job this pass: its When holds and, asked with an item, that
    // item does not rest on this machine (BackedOff).
    internal bool May(Worker w, WorkItem? item, HarnessOptions o, IReadOnlyCollection<string> down)
    {
        return WhenHolds(w, o, down) && (item is null || !BackedOff(item));
    }

    // Whether a worker may start this pass: every condition of its When, and of each named one it uses.
    bool WhenHolds(Worker w, HarnessOptions o, IReadOnlyCollection<string> down)
    {
        if (_unready.ContainsKey(w.Name)) return false;
        var now = DateTimeOffset.UtcNow;
        var readings = new Readings(now, over => load.Cpu(now, over), over => load.Memory(now, over), jobs.Agent.Usage);
        return w.Options.When.Use.Select(u => o.Conditions[u]).Append(w.Options.When).All(c => Conditions.Hold(c, readings, down));
    }

    IReadOnlyDictionary<string, int> WorkerMax()
    {
        return _workers.Where(w => w.Options.Max is not null).ToDictionary(w => w.Name, w => w.Options.Max!.Value);
    }

    IReadOnlyDictionary<string, int> RunningByWorker()
    {
        return _running.Values.Where(r => r.Item.Worker is not null).GroupBy(r => r.Item.Worker!).ToDictionary(g => g.Key, g => g.Count());
    }

    // What links a PR to its story, in the fleet's own key and branch prefixes.
    internal static string LinksOf(HarnessOptions o)
    {
        var key = o.Names().Key;
        var branches = string.Join(" or ", o.Repositories.Select(r => r.BranchPrefix).Distinct().Select(b => $"`{b}/{key}-N`"));
        return HarnessTexts.Fill(o.Texts.Links, ("key", key), ("branches", branches));
    }

    // The planner's knobs, as this project configured them.
    internal static PlannerOptions PlannerOptionsOf(HarnessOptions o)
    {
        var suite = o.Texts.SuiteRedTitle;
        var slot = suite.IndexOf("{product}", StringComparison.Ordinal);
        // Options that name no fleet key (no default repository, no board key) keep the planner's own words.
        var named = !string.IsNullOrWhiteSpace(o.Board.Key) || o.Repositories.Count(r => r.Label is null) == 1;
        var rounds = o.Workers.Values.Where(w => string.Equals(w.Type, "Develop", StringComparison.OrdinalIgnoreCase) && w.Filter.Pr == "open").ToList();
        return new PlannerOptions(o.Gate)
        {
            Gated = o.Repositories.Where(r => r.Label is not null && r.Gated).Select(r => r.Name).ToHashSet(StringComparer.Ordinal),
            WipLimit = o.WipLimit,
            Zone = MilestonePace.ZoneOf(o),
            Links = named ? LinksOf(o) : new PlannerOptions().Links,
            OrphanGrace = TimeSpan.FromMinutes(o.OrphanGraceMinutes),
            UnrunnableDrivers = o.UnrunnableDrivers,
            SuiteRedTitle = suite,
            SuiteRedPrefix = slot < 0 ? suite : suite[..slot],
            MainRedPrefix = o.Texts.MainRedTitle,
            ReleaseProducts = o.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase) && w.Product is not null && w.Repository is null)
                .Select(w => w.Product!).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            PinSuites = [.. Builds.PinSuites.Fleet(o).Select(s => s.Product)],
            PinSuitesLacked = [.. Builds.PinSuites.Skipped(o, null, command: false).Select(s => s.Product)],
            RoundsElsewhere = rounds.Count > 0 && !rounds.Any(w => w.Enabled),
            ReleaseLabel = string.IsNullOrWhiteSpace(o.Board.ReleaseLabel) ? null : o.Board.ReleaseLabel,
            Products = string.IsNullOrWhiteSpace(o.Board.ReleaseLabel) ? new Dictionary<string, IReadOnlyCollection<string>>() : ReleaseIssues.Products(o),
            ReleasePrefixes = string.IsNullOrWhiteSpace(o.Board.ReleaseLabel) ? new Dictionary<string, string>() : ReleaseIssues.PrefixesOf(o.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase))),
            ReleaseWalked = o.Texts.ReleaseWalked,
            Rings = string.IsNullOrWhiteSpace(o.Board.ReleaseLabel) ? new Dictionary<string, RingOptions>() : ReleaseIssues.RingsOf(o),
        };
    }

    internal async Task<string?> Start(WorkItem item, CancellationToken ct)
    {
        var o = options.Value;
        // A QA drain is no story's: it holds the browser, not a story lock.
        var story = item.Story;
        var (warm, keep) = SlotOf(item);
        if (workspace.Take(warm, keep, item.Kind == WorkKind.Dev ? s => !Browsers.Failed(s) : null) is not { } slot) return null;
        var id = $"{DateTimeOffset.UtcNow:MMddHHmmss}-{JobContext.HolderOf(item)}";
        if (story is { } sn && !_starting.TryAdd(sn, id))
        {
            log.LogInformation("#{Story}: another start is in flight — skipped", sn);
            workspace.Give(slot);
            return null;
        }
        // Until the job is in _running the story is _starting's: the sweep must not read its lock as dead.
        RunningJob running;
        try
        {
            var held = false;
            LockHolder? holder = null;
            try
            {
                if (story is { } n)
                {
                    holder = new LockHolder(o.Machine, id, item.Kind.ToString(), DateTimeOffset.UtcNow, _instance);
                    held = await locks.TryAcquire(n, holder, ct);
                    if (!held)
                    {
                        log.LogInformation("#{Story}: locked by someone else — skipped", n);
                        workspace.Give(slot);
                        return null;
                    }
                    // The board may have moved since the read: a lock label written meanwhile is someone else's job.
                    var labels = await board.Labels(n, ct);
                    if (labels.Overlaps(Labels.Locks))
                    {
                        log.LogInformation("#{Story}: a lock label appeared since the read — skipped", n);
                        await locks.Release(n, holder, ct);
                        workspace.Give(slot);
                        return null;
                    }
                    // A round's PR whose head moved since the read waits for the gate on the new head.
                    if (await MovedSince(item, ct) is { } head)
                    {
                        log.LogInformation("#{Story}: PR #{Pr} moved to {Head} since the read at {Sha} — skipped, the gate judges the new head", n, item.Pr, head, item.Sha);
                        await locks.Release(n, holder, ct);
                        workspace.Give(slot);
                        return null;
                    }
                    if (await Capped(item, n, ct))
                    {
                        log.LogWarning("#{Story}: {Item} is past its worker's daily cap — ruling", n, item);
                        await locks.Release(n, holder, ct);
                        workspace.Give(slot);
                        return null;
                    }
                }
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                log.LogWarning(e, "#{Story}: could not start {Item}", story, item);
                if (held) await Quietly(() => locks.Release(story!.Value, holder!, CancellationToken.None), "lock release");
                workspace.Give(slot);
                return null;
            }

            // A product's cut, and a pin's gate, is one harness's at a time, a hand's or a plan's: the
            // lock is a ref, which the code host creates atomically, so two machines that both read it as
            // due do not both run it.
            if (CutOf(item) is { } cut)
            {
                _cutting[cut] = id;
                var mine = false;
                try
                {
                    mine = await locks.TryAcquire(cut, new LockHolder(o.Machine, id, item.Kind.ToString(), DateTimeOffset.UtcNow, _instance), ct);
                }
                catch (Exception e) when (!ct.IsCancellationRequested)
                {
                    log.LogWarning(e, "{Item}: its lock could not be taken", item);
                }
                if (!mine)
                {
                    _cutting.TryRemove(new KeyValuePair<string, string>(cut, id));
                    log.LogInformation("{Item}: another harness holds {Lock} — skipped", item, cut);
                    if (held) await Quietly(() => locks.Release(story!.Value, holder!, CancellationToken.None), "lock release");
                    workspace.Give(slot);
                    return null;
                }
            }

            running = new RunningJob(id, item, slot, DateTimeOffset.UtcNow, jobs.LogPath(item, DateTimeOffset.UtcNow));
            jobs.Pin(item);
            _running[id] = running;
            if (CutOf(item) is { } taken) _cutting.TryRemove(new KeyValuePair<string, string>(taken, id));
        }
        finally
        {
            if (story is { } sr) _starting.TryRemove(new KeyValuePair<int, string>(sr, id));
        }

        IJob job = item.Kind switch
        {
            WorkKind.Dev => new DevJob(item, jobs, history),
            WorkKind.Review => new ReviewJob(item, jobs, history),
            WorkKind.Gate => new GateJob(item, jobs),
            WorkKind.Main => new MainGateJob(item, jobs),
            WorkKind.Qa => new QaJob(item, jobs, history, Tenants.Handler),
            WorkKind.Release => new ReleaseJob(item, jobs, history),
            WorkKind.Ship => new ShipJob(item, jobs),
            WorkKind.Watch => new WatchJob(item, jobs, watches),
            WorkKind.Standup => new StandupJob(item, jobs, () => _lit, () => _releases),
            WorkKind.Packages => new PackagesJob(item, jobs),
            _ => new AnalyzeJob(item, jobs, history),
        };
        try
        {
            history.Record(new JobRecord(id, item.ToString(), story, running.Started, null, null, running.LogPath));
            stats.Started(story, running.Started);
        }
        catch (Exception e)
        {
            log.LogError(e, "#{Story}: bookkeeping failed at the start of {Item} — released", story, item);
            _running.TryRemove(id, out _);
            jobs.Forget(item);
            history.Forget(id);
            if (story is { } sl) await Quietly(() => locks.Release(sl, new LockHolder(o.Machine, id, item.Kind.ToString(), running.Started, _instance), CancellationToken.None), $"#{sl} lock release");
            if (CutOf(item) is { } cl) await Quietly(() => locks.Release(cl, new LockHolder(o.Machine, id, item.Kind.ToString(), running.Started, _instance), CancellationToken.None), $"{cl} lock release");
            workspace.Give(slot);
            // A work root that refuses a write (a full disk) refuses every job's start alike: the harness pauses until it takes one again.
            if (e is IOException or UnauthorizedAccessException) PauseShared(new SharedStepException(WorkRootWrite, e.Message, () => { history.Save(); return Task.CompletedTask; }, e));
            return null;
        }
        if (_planned.TryRemove(PlannedKey(item), out var planned)) _waited[id] = running.Started - planned;
        log.LogInformation("→ {Item} on slot {Slot} [{Id}]", item, slot, id);
        _sailing[id] = Task.Run(() => Sail(job, running), CancellationToken.None);
        return id;
    }

    internal async Task Sail(IJob job, RunningJob running)
    {
        var story = running.Item.Story;
        string outcome;
        JobOutcome? ended = null;
        var provider = false;
        var stopped = false;
        var shared = false;
        var machine = false;
        var stop = _stops.GetOrAdd(running.Id, _ => CancellationTokenSource.CreateLinkedTokenSource(_jobsStop.Token));
        try
        {
            var result = await job.Run(running.Slot, running.LogPath, stop.Token);
            // A job that lost its lock and ended anyway still ends as stopped: its ending's actions are not its to take.
            if (jobs.Lost(running.Item)) throw new OperationCanceledException(stop.Token);
            outcome = result.Summary;
            ended = result;
            if (result.Idle) _backoff[BackoffKey(running.Item)] = DateTimeOffset.UtcNow + Backoff;
            if (running.Item.Kind == WorkKind.Dev && result.HeldUntil is { } left) _backoff[BackoffKey(running.Item)] = left;
            if (running.Item is { Kind: WorkKind.Qa, Story: { } walked })
            {
                if (result.HeldUntil is { } held) _walkAgain[walked] = held;
                else if (QaJob.WaitsForTheCut(result)) _walked[walked] = DateTimeOffset.UtcNow;
                else if (result.Event == "NotLive") _notLive[walked] = DateTimeOffset.UtcNow + QaJob.DoubtRecheck;
                else if (result.Event is not null) _walkAgain[walked] = DateTimeOffset.UtcNow + QaJob.DoubtRecheck;
            }
            if (result.QuotaUntil is { } until)
            {
                DateTimeOffset wall;
                lock (_gate)
                {
                    _quotaUntil = wall = LaterWall(_quotaUntil, until);
                    Persist();
                }
                log.LogWarning("out of quota until {Until} UTC — no agent starts; builds go on", WallClock(wall, DateTimeOffset.UtcNow));
            }
            // What the job's ending does on the board: its worker's actions, or its type's when the
            // steps planned it. Under the story's lock still: nobody moves it between the two.
            // A comment signs as the worker's seat, when it has one.
            var worker = Known.FirstOrDefault(w => w.Name == running.Item.Worker);
            var on = worker?.On ?? WorkerTypes.Of(running.Item.Kind)?.Defaults;
            var signature = worker?.Options.Seat is { } seat && options.Value.Seats.TryGetValue(seat, out var s0) && s0.Signature.Length > 0 ? s0.Signature : options.Value.Texts.Signature;
            if (story is { } s && on is not null)
            {
                foreach (var (evt, action) in JobEvents.Actions(on, result))
                {
                    await Quietly(() => JobEvents.Apply(board, s, evt, action, signature, result.Report, jobs.Announced(running.Item), options.Value.Texts, CancellationToken.None), $"#{s} on {evt}: {action}");
                }
                if (worker is not null && JobEvents.Settles(worker.Type, on, result))
                {
                    _settled[SettledKey(worker.Name, s)] = DateTimeOffset.UtcNow;
                    state.Settle(_settled);
                }
            }
        }
        // Not the story's break: nothing counts toward stalled, and nothing is said on it but what a seat's
        // job said of its agent's API (AgentApiException); it goes back as a break puts it.
        catch (ProviderException e) when (ProviderWait(e) is not null)
        {
            provider = true;
            outcome = ProviderOutcome(e);
            var until = DateTimeOffset.UtcNow + ProviderWait(e)!.Value;
            _backoff[BackoffKey(running.Item)] = until;
            if (e.RetryAfter is not null)
            {
                lock (_gate) _limitedUntil = LaterWall(_limitedUntil, until);
            }
            log.LogWarning(e, "{Item} ended on the provider: {Outcome}", running.Item, outcome);
            if (story is { } n && !jobs.Freed(running.Item))
            {
                await LockLabelOff(running.Item, n);
                await BackToReady(running.Item, n);
            }
        }
        // The harness's own machinery failed for every job alike: it pauses itself and says so on its status; the story is put back as it was, with nothing said and nothing counted.
        catch (SharedStepException e)
        {
            // A host that is stopping does not pause: the job ends as the stop it is.
            if (stop.IsCancellationRequested)
            {
                stopped = true;
                outcome = await Stopped(running, story);
            }
            else
            {
                shared = true;
                outcome = $"paused — {e.Message}";
                PauseShared(e);
            }
            if (story is { } n && !jobs.Freed(running.Item))
            {
                await LockLabelOff(running.Item, n);
                await BackToReady(running.Item, n);
            }
        }
        // The host's stop is asked, not a fault: nothing is said on the story; it goes back as a break puts it.
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            stopped = true;
            outcome = await Stopped(running, story);
            log.LogInformation("{Item} {Outcome}", running.Item, outcome);
            if (story is { } n && !jobs.Freed(running.Item))
            {
                await LockLabelOff(running.Item, n);
                await BackToReady(running.Item, n);
            }
        }
        // The machine's own workspace, not the story: every job of the worker would break the same way, so the
        // worker backs off on this machine, the fault is said once in its log, and the story goes back as a break puts it.
        catch (WorkspaceFault e)
        {
            machine = true;
            if (e.HoldsSlot) workspace.Hold(running.Slot);
            outcome = $"machine fault — {e.Step}";
            var key = WorkerKey(running.Item) ?? BackoffKey(running.Item);
            if (!Holds(key))
            {
                log.LogError(e, "machine fault on {Machine}: worker {Worker} cannot prepare its workspace ({Step}) — no job of it starts here for {Minutes} minutes", options.Value.Machine, running.Item.Worker ?? running.Item.Kind.ToString().ToLowerInvariant(), e.Step, Backoff.TotalMinutes);
            }
            _backoff[key] = DateTimeOffset.UtcNow + Backoff;
            if (story is { } n && !jobs.Freed(running.Item))
            {
                await LockLabelOff(running.Item, n);
                await BackToReady(running.Item, n);
            }
        }
        // A gate that ran out its clock while the kernel reports the machine saturated: the PR already says so
        // (GateJob.Judge), the machine's log says it once, and the head is gated again after the back-off.
        catch (GateJob.MachineSaturated e)
        {
            machine = true;
            outcome = $"machine saturated — {e.Reading}";
            _backoff[BackoffKey(running.Item)] = DateTimeOffset.UtcNow + Backoff;
            log.LogError("machine saturated on {Machine}: the gate of PR #{Pr} ran out its clock ({Reading}) — gated again in {Minutes} minutes", options.Value.Machine, running.Item.Pr, e.Reading, Backoff.TotalMinutes);
            if (story is { } n && !jobs.Freed(running.Item))
            {
                await LockLabelOff(running.Item, n);
                await BackToReady(running.Item, n);
            }
        }
        catch (Exception e)
        {
            outcome = $"failed: {e.Message}";
            // A job that broke is not sent again on the next pass: it would break the same way, every pass.
            _backoff[BackoffKey(running.Item)] = DateTimeOffset.UtcNow + Backoff;
            LogBreak(log, e, running.Item);
            if (story is { } n && !jobs.Freed(running.Item))
            {
                await LockLabelOff(running.Item, n);
                // Every break is said on the story with its marker; the second in a row is not backed
                // off but stopped, loud: a job that broke twice breaks every ten minutes forever.
                var o = options.Value;
                var kind = running.Item.Kind.ToString().ToLowerInvariant();
                var twice = false;
                if (!stop.IsCancellationRequested && !jobs.Lost(running.Item))
                {
                    await Quietly(async () =>
                    {
                        var since = await jobs.LastLift(n);
                        twice = jobs.Markers.InARow(await board.Comments(n), Markers.Broke, await jobs.Repo.Login(), since) >= 1;
                        var said = HarnessTexts.Fill(twice ? o.Texts.JobBrokeTwice : o.Texts.JobBroke, ("kind", kind), ("error", e.Message), ("machine", o.Machine));
                        var stalls = twice && !(await board.Labels(n)).Contains(Labels.Stalled);
                        if (stalls) await board.AddLabels(n, Labels.Stalled);
                        await board.Comment(n, $"{said} {o.Texts.Signature}\n{Markers.Broke}{(stalls ? $"\n{Markers.BrokeStalled}" : "")}");
                    }, $"#{n} break said");
                }
                if (twice)
                {
                    outcome += " — broke twice, stalled";
                }
                else
                {
                    await BackToReady(running.Item, n);
                }
            }
        }
        finally
        {
            // A lost job's locks are another harness's or gone; one of them still this machine's is its sweep's (SweepReason).
            var lost = jobs.Lost(running.Item);
            // A lift the job announced and its ending never made: said before the lock goes, while nobody else lifts it.
            if (story is { } held && !lost && jobs.Announced(running.Item) is { Count: > 0 } unmade) await Quietly(() => Lifts.Withdraw(board, held, [.. unmade], options.Value.Texts, log), $"#{held} lift withdrawn");
            if (story is { } n && !lost && !jobs.Freed(running.Item)) await Quietly(() => locks.Release(n, new LockHolder(options.Value.Machine, running.Id, running.Item.Kind.ToString(), running.Started, _instance), CancellationToken.None), $"#{n} lock release");
            if (jobs.Taken(running.Item) is { } taken && !lost) await Quietly(() => locks.Release(taken, new LockHolder(options.Value.Machine, running.Id, running.Item.Kind.ToString(), running.Started, _instance), CancellationToken.None), $"#{taken} lock release");
            if (CutOf(running.Item) is { } cut && !lost) await Quietly(() => locks.Release(cut, new LockHolder(options.Value.Machine, running.Id, running.Item.Kind.ToString(), running.Started, _instance), CancellationToken.None), $"{cut} lock release");
            leases.ReleaseHolder(JobContext.HolderOf(running.Item));
            workspace.Give(running.Slot);
            lock (_losing)
            {
                _running.TryRemove(running.Id, out _);
                jobs.Forget(running.Item);
            }
            _sailing.TryRemove(running.Id, out _);
            if (_stops.TryRemove(running.Id, out var done)) done.Dispose();
            _handStopped.TryRemove(running.Id, out _);
        }
        var ending = provider ? ProviderResult : stopped ? StoppedResult : shared ? SharedResult : machine ? MachineResult : ended is null ? "broke" : ended.Quiet ? "quiet" : ended.Failed ? "failed" : "ok";
        // A failure recording the end is logged, never left to fault the task: the history is written whatever the metrics did, and it holds the job ended in memory even when its file write fails.
        try
        {
            metrics.JobEnded(running.Item.Kind.ToString().ToLowerInvariant(), ending is "broke" or ProviderResult or StoppedResult or SharedResult or MachineResult ? ending : "ok", jobs.RepoOf(running.Item).Name);
            TimeSpan? waited = _waited.TryRemove(running.Id, out var wait) ? wait : null;
            await Quietly(() =>
            {
                // A provider's outage, the host's stop, the harness's pause or the machine's fault is not the crew's work, as the quota wall is not.
                if (!provider && !stopped && !shared && !machine) stats.Ended(running.Item.Kind, story, running.Started, DateTimeOffset.UtcNow, waited, ended);
                // A review that read its PR clean lands it (ReviewJob.Land): the story's PR merged.
                if (running.Item is { Kind: WorkKind.Review, Pr: { } pr } && ended?.Event == "Clean") stats.Merged(pr, story, DateTimeOffset.UtcNow);
                return Task.CompletedTask;
            }, "stats");
        }
        catch (Exception e)
        {
            log.LogError(e, "{Item} [{Id}]: its metrics failed", running.Item, running.Id);
        }
        try
        {
            history.Record(new JobRecord(running.Id, running.Item.ToString(), story, running.Started, DateTimeOffset.UtcNow, outcome, running.LogPath, ending, jobs.TookSeat(running.LogPath)));
            log.LogInformation("✓ {Item} [{Id}]: {Outcome}", running.Item, running.Id, outcome);
        }
        catch (Exception e)
        {
            log.LogError(e, "{Item} [{Id}]: recording its end failed", running.Item, running.Id);
        }
        StopIfDrained();
        Wake();
    }

    // A stopped job's outcome. A hand's stop of a job with a story leaves `hand` on it and says so once, before
    // its lock is released, so no harness takes it again until a hand lifts the label.
    async Task<string> Stopped(RunningJob running, int? story)
    {
        if (jobs.Lost(running.Item)) return LostOutcome;
        if (!_handStopped.TryRemove(running.Id, out var hand)) return "stopped with the host";
        if (story is { } n)
        {
            var o = options.Value;
            await Quietly(() => board.AddLabels(n, Labels.Hand), $"#{n} {Labels.Hand} on");
            var said = HarnessTexts.Fill(o.Texts.HandStopped, ("by", hand.By), ("kind", running.Item.Kind.ToString().ToLowerInvariant()), ("machine", o.Machine), ("at", $"{hand.At:HH:mm}"), ("why", hand.Why is null ? "" : $": {hand.Why}"));
            await Quietly(() => board.Comment(n, $"{said} {o.Texts.Signature}"), $"#{n} hand stop said");
        }
        return hand.Outcome;
    }

    sealed record HandStop(string By, DateTimeOffset At, string? Why)
    {
        public string Outcome => $"stopped by {By} at {At:HH:mm} UTC{(Why is null ? "" : $": {Why}")}";
    }

    internal const string LostOutcome = "stopped — its lock went to another harness";

    // The head a round's PR stands at now, when it is no longer the one the pass planned the round on.
    internal async Task<string?> MovedSince(WorkItem item, CancellationToken ct = default)
    {
        if (item.Kind != WorkKind.Dev || item.Pr is not { } pr || item.Sha is not { } planned) return null;
        var head = (await jobs.Repos.Of(item.PrRepo ?? jobs.Repo.Name).Pr(pr, ct)).HeadSha;
        return head == planned ? null : head;
    }

    // A story this machine already spent its worker's DailyCap of agents on, in a day and since a hand
    // last lifted a hold: it takes `ruling` and says why, once — the label holds it until a hand
    // lifts it, and that lift, never one of the harness's own, starts the count again. A red's story waits for no hand, and a job sent
    // by hand is the hand's own call. The why goes on the story before the label: a `ruling` nobody explained
    // holds it with no word of why. A refusal of either is logged with the story and backs it off: a refused
    // comment leaves no label and the next try makes both; a refused label leaves the why, and the next try,
    // reading it as the story's newest comment, only labels.
    internal async Task<bool> Capped(WorkItem item, int n, CancellationToken ct = default)
    {
        var o = options.Value;
        if (StoryCounts.CapOf(o, item) is not { } cap) return false;
        var holder = JobContext.HolderOf(item);
        var now = DateTimeOffset.UtcNow;
        if (history.Seated(holder, StoryCounts.CapSince(null, now)) < cap) return false;
        var count = history.Seated(holder, StoryCounts.CapSince(await jobs.LastLift(n, ct), now));
        if (count < cap || o.Texts.IsRed((await board.Story(n, ct)).Title)) return false;
        var said = HarnessTexts.Fill(o.Texts.DailyCap, ("count", count), ("kind", item.Kind.ToString().ToLowerInvariant()), ("machine", o.Machine));
        var why = $"{said} {o.Texts.Signature}";
        try
        {
            var newest = (await board.Comments(n, ct)).MaxBy(c => c.At);
            if (newest?.Body.Trim() != why.Trim()) await board.Comment(n, why);
        }
        catch (ProviderException e)
        {
            log.LogWarning("#{Story}: past its worker's daily cap, and the comment that says so was refused — no `ruling` yet: {Error}", n, e.Message);
            _backoff[BackoffKey(item)] = DateTimeOffset.UtcNow + Backoff;
            return true;
        }
        try
        {
            await board.AddLabels(n, Labels.Ruling);
        }
        catch (ProviderException e)
        {
            log.LogWarning("#{Story}: past its worker's daily cap and said so, but `ruling` was refused: {Error}", n, e.Message);
            _backoff[BackoffKey(item)] = DateTimeOffset.UtcNow + Backoff;
        }
        return true;
    }

    // The story goes back where the next pass can take it again: its job's lock label off. Not a lost
    // job's: the story is another harness's.
    async Task LockLabelOff(WorkItem item, int n)
    {
        if (jobs.Lost(item)) return;
        var lockLabel = item.Kind switch
        {
            WorkKind.Dev => Labels.Claimed,
            WorkKind.Review => Labels.Review,
            WorkKind.Analyze => Labels.Analyzing,
            _ => null,
        };
        if (lockLabel is not null) await Quietly(() => board.RemoveLabel(n, lockLabel), $"#{n} {lockLabel} off");
    }

    // A Dev cut off mid-voyage with no PR goes to Ready, or it would sit In-Progress, where nothing takes a story.
    async Task BackToReady(WorkItem item, int n)
    {
        if (item.Kind == WorkKind.Dev && item.Pr is null && !jobs.Lost(item))
        {
            await Quietly(() => board.SetStage(n, Stages.Ready, CancellationToken.None), $"#{n} back to Ready");
        }
    }

    // Cleanup never throws: one failed step must not skip the ones after it.
    async Task Quietly(Func<Task> step, string what)
    {
        try
        {
            await step();
        }
        catch (Exception e)
        {
            log.LogWarning("{What} failed: {Error}", what, e.Message);
        }
    }
}
