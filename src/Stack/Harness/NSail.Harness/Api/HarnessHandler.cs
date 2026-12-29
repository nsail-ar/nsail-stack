// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Injection.Annotations;
using NSail.Messaging;
using NSail.Problems;

namespace NSail.Harness.Api;

// The harness's API: what it shows of itself and the switches a hand flips.
[Injectable]
public sealed class HarnessHandler(HarnessLoop loop, HarnessOptions options, JobHistory history, JobStats stats, BuildLeases leases, LoadSamples load, Agents.IAgent agent, Repositories.RepositorySet repos, Lanes.IPressure pressure, Jobs.JobContext ctx, OpsSettings settings) :
    IHandler<GetStatus, HarnessStatus>,
    IHandler<ListJobs, JobsView>,
    IHandler<GetStats, HarnessStatsView>,
    IHandler<PauseHarness>,
    IHandler<ResumeHarness>,
    IHandler<RestartHarness>,
    IHandler<WakeHarness>,
    IHandler<TakeNewStories>,
    IHandler<SetSetting, SettingInForce>,
    IHandler<RunJob, string>,
    IHandler<StopJob>,
    IHandler<AcquireBuildLease, Guid>,
    IHandler<ReleaseBuildLease>,
    IHandler<GetAffected, AffectedWork>
{
    // When a hand's act is made.
    internal Func<DateTimeOffset> Now { get; init; } = () => DateTimeOffset.UtcNow;

    public Task<HarnessStatus> Handle(GetStatus message, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new HarnessStatus
        {
            Repository = options.DefaultRepository.Name,
            Machine = options.Machine,
            Version = HarnessVersion.Current,
            HostVersion = Assembly.GetEntryAssembly() is { } host ? HarnessVersion.Of(host) : null,
            Paused = loop.Paused,
            PausedBy = loop.PausedBy,
            RestartsBy = loop.RestartsBy,
            AgentsOffUntil = loop.AgentsOffUntil,
            Readings = Read(),
            TakeNew = loop.TakeNew,
            Browsers = loop.Browsers.Slots,
            BrowsersFailing = loop.Browsers.MachineFailure,
            LabelsFailing = loop.LabelsFailing,
            AndonStillSince = loop.AndonStillSince,
            AndonsStill = loop.AndonsStill,
            Running = [.. loop.Running],
            Last = loop.Last,
        });
    }

    MachineReadings Read()
    {
        var now = DateTimeOffset.UtcNow;
        return new MachineReadings
        {
            Cpu1 = Round(load.Cpu(now, TimeSpan.FromMinutes(1))),
            Cpu5 = Round(load.Cpu(now, TimeSpan.FromMinutes(5))),
            Memory5 = Round(load.Memory(now, TimeSpan.FromMinutes(5))),
            Pressure = pressure.Read() is { } p ? new PressureView { MemoryFull = p.MemoryFull, CpuSome = p.CpuSome, AvailableMb = p.AvailableMb, TotalMb = p.TotalMb } : null,
            Quota = [.. agent.Usage.Select(w => new QuotaReading { Window = w.Name, Used = Math.Round(w.Utilization * 100, 1), Pace = Math.Round(w.PaceAt(now), 2), ResetsAt = w.ResetsAt })],
        };
    }

    static double? Round(double? value)
    {
        return value is { } v ? Math.Round(v, 1) : null;
    }

    public Task<JobsView> Handle(ListJobs message, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new JobsView
        {
            Running = [.. loop.Running],
            Builds = new BuildsView { Limit = leases.Limit, Held = leases.Holders(), Waiting = leases.Waiting },
            Recent = [.. history.Jobs().TakeLast(Math.Max(0, message.Recent)).Reverse()],
        });
    }

    public Task<HarnessStatsView> Handle(GetStats message, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(stats.View(message.Range, DateTimeOffset.UtcNow));
    }

    public Task Handle(PauseHarness message, CancellationToken cancellationToken = default)
    {
        loop.Pause(string.IsNullOrWhiteSpace(message.Why) ? "a hand" : message.Why);
        return Task.CompletedTask;
    }

    public Task Handle(RestartHarness message, CancellationToken cancellationToken = default)
    {
        loop.Restart(string.IsNullOrWhiteSpace(message.Why) ? "a deploy" : message.Why, message.Within is { } minutes ? TimeSpan.FromMinutes(minutes) : null);
        return Task.CompletedTask;
    }

    public Task Handle(ResumeHarness message, CancellationToken cancellationToken = default)
    {
        loop.Resume();
        return Task.CompletedTask;
    }

    public Task Handle(WakeHarness message, CancellationToken cancellationToken = default)
    {
        loop.Wake();
        return Task.CompletedTask;
    }

    public Task Handle(TakeNewStories message, CancellationToken cancellationToken = default)
    {
        loop.SetTakeNew(message.Take, Now());
        return Task.CompletedTask;
    }

    public Task<SettingInForce> Handle(SetSetting message, CancellationToken cancellationToken = default)
    {
        var by = string.IsNullOrWhiteSpace(message.By) ? "a hand" : OpsSettings.Said(message.By.Trim(), 100);
        var asked = message.Value ?? default;
        try
        {
            // The switch has one truth, the loop's: POST take-new's.
            if (message.Path == nameof(HarnessOptions.TakeNew))
            {
                loop.SetTakeNew(settings.ReadTakeNew(asked), Now(), by);
                return Task.FromResult(new SettingInForce(message.Path, OpsSettings.Element(loop.TakeNew)));
            }
            var value = settings.Set(message.Path, asked, by, Now());
            loop.Reconfigure();
            return Task.FromResult(new SettingInForce(message.Path, value));
        }
        catch (SettingRefused e)
        {
            throw (BusinessException)BusinessProblem.RuleViolation("harness.setting.refused", e.Message);
        }
    }

    public async Task<string> Handle(RunJob message, CancellationToken cancellationToken = default)
    {
        var item = message.Kind switch
        {
            WorkKind.Release when message.Product is { } p => new WorkItem(WorkKind.Release, null, null, "manual", "by hand", ProductName: p),
            WorkKind.Qa when message.Story is not null => new WorkItem(WorkKind.Qa, message.Story, null, "manual", "by hand"),
            WorkKind.Review or WorkKind.Gate when message.Story is not null && message.Pr is not null => new WorkItem(message.Kind, message.Story, message.Pr, "manual", "by hand", PrRepo: message.Repository),
            WorkKind.Dev or WorkKind.Analyze when message.Story is not null => new WorkItem(message.Kind, message.Story, message.Pr, "manual", "by hand"),
            _ => null,
        };
        if (item is null || message.Repository is not null && item.Kind is not (WorkKind.Review or WorkKind.Gate))
        {
            throw (BusinessException)BusinessProblem.RuleViolation("harness.run.shape", "A Release takes a product; a Review and a Gate a story and a PR, and a repository when it is not the default; a Dev and an Analyze a story.");
        }
        var repo = item.PrRepo is { } name ? repos.All.FirstOrDefault(r => r.Name == name) ?? throw (BusinessException)BusinessProblem.NotFound("Repository", name) : repos.Default;
        if (!repos.Gates(repo.Name)) throw (BusinessException)BusinessProblem.RuleViolation("harness.run.ungated", $"{repo.Name} is not Gated: its own CI and its own review judge its PRs.");
        // The default repository's PR names none, as the planner's items do.
        if (repos.IsDefault(repo.Name)) item = item with { PrRepo = null };
        if (item.Kind is WorkKind.Review or WorkKind.Gate && !SnapshotReader.OwnsHead((await repo.Pr(item.Pr!.Value, cancellationToken)).HeadRepo, repo.Name))
        {
            throw (BusinessException)BusinessProblem.RuleViolation("harness.run.fork", "A PR whose head lives in another repository is never gated or reviewed.");
        }
        return await loop.Force(item, cancellationToken) ?? throw (BusinessException)BusinessProblem.InvalidState("no free slot, or the story is locked");
    }

    public Task Handle(StopJob message, CancellationToken cancellationToken = default)
    {
        if (!loop.Stop(message.Id, string.IsNullOrWhiteSpace(message.By) ? "a hand" : message.By, string.IsNullOrWhiteSpace(message.Why) ? null : message.Why)) throw (BusinessException)BusinessProblem.NotFound("RunningJob", message.Id);
        return Task.CompletedTask;
    }

    public async Task<Guid> Handle(AcquireBuildLease message, CancellationToken cancellationToken = default)
    {
        return (await leases.Acquire(message.Holder, message.Rank, BuildTurn.Lane, cancellationToken, pid: message.Pid)).Id;
    }

    public Task Handle(ReleaseBuildLease message, CancellationToken cancellationToken = default)
    {
        if (!leases.Release(message.Id)) throw (BusinessException)BusinessProblem.NotFound("BuildLease", message.Id);
        return Task.CompletedTask;
    }

    // The checkout is the slot the harness gave the running job that holder names, in the repository
    // named: the caller names, and the harness alone decides where that is. A base that cannot be read
    // proves nothing narrower, so the whole solution builds. A repository that gives a PR's selected run
    // its minutes is answered with what that run would run of each browser suite too, by the records a
    // PR's gate selects by.
    public async Task<AffectedWork> Handle(GetAffected message, CancellationToken cancellationToken = default)
    {
        var jobs = loop.Running.Where(j => Jobs.JobContext.HolderOf(j.Item) == message.Holder).ToList();
        if (jobs.Count == 0) throw (BusinessException)BusinessProblem.NotFound("RunningJob", message.Holder);
        if (jobs.Count > 1) throw (BusinessException)BusinessProblem.InvalidState($"{jobs.Count} running jobs hold as {message.Holder}");
        var repo = message.Repository is null ? ctx.Repo
            : ctx.Repos.All.FirstOrDefault(r => r.Name == message.Repository) ?? throw (BusinessException)BusinessProblem.NotFound("Repository", message.Repository);
        var builder = ctx.BuilderOf(repo)
            ?? throw (BusinessException)BusinessProblem.RuleViolation("harness.affected.build", $"{repo.Name} names no Build: what it affects is not the harness's to say.");
        var workspace = ctx.WorkspaceOf(repo);
        var dir = workspace.SlotPath(jobs[0].Slot);
        if (!Directory.Exists(dir)) throw (BusinessException)BusinessProblem.InvalidState($"slot {jobs[0].Slot} holds no checkout of {repo.Name}");
        var mergeBase = await MergeBase(workspace, dir);
        return await builder.Work(dir, mergeBase, cancellationToken, await Suites(repo, workspace, dir, cancellationToken));
    }

    // Each suite's newest record, the fleet's or this disk's (this disk's alone when the fleet's do not
    // read), as a PR's gate reads them (GateJob.Readable); no environment, since nothing runs. Null when
    // the repository's Build gives a selected run no minutes.
    async Task<Builds.GateSuites?> Suites(Repositories.IRepository repo, Lanes.Workspace workspace, string dir, CancellationToken ct)
    {
        if (ctx.Repos.OptionsOf(repo).Build is not { GateMinutes: > 0 }) return null;
        var (fleet, _) = await Builds.FleetRecords.Read(dir, workspace.Url, workspace.Guard, ct);
        var records = Jobs.GateJob.Readable(options, Builds.SuiteRecords.Load(options.WorkRoot, repo.Name), fleet);
        return new Builds.GateSuites(records.FirstOrDefault(r => r.Suite is null), [.. records.Where(r => r.Suite is not null).Select(r => new Builds.GateSuite(r, new Dictionary<string, string>()))]);
    }

    static async Task<string> MergeBase(Lanes.Workspace workspace, string dir)
    {
        try
        {
            var tip = await workspace.RemoteTip(dir);
            var found = await Lanes.Shell.Run("git", ["merge-base", "HEAD", tip], dir, stdoutOnly: true);
            return found.ExitCode == 0 ? found.Output.Trim() : "";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            return "";
        }
    }
}
