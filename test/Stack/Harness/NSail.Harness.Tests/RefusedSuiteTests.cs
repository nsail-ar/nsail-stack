// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// A whole pass that takes the job of a red, a suite, with a PR's gate and main's: the gates are set
// aside only once the suite started. Every job started stands at its first call to the code host, and
// the loop at its second pass.
// In JobLimitTests' collection: that class counts the jobs every loop of the process ends.
[Collection(nameof(JobLimitTests))]
public sealed class RefusedSuiteTests : IAsyncLifetime
{
    const int Red = 1;
    const int Built = 2;
    const string Gating = "gating";

    readonly string _root = Directory.CreateTempSubdirectory("refused-suite").FullName;
    readonly MemoryBoard _board = new();
    readonly HarnessMetrics _metrics = new();
    readonly FakeGitHub.Lifetime _host = new();
    HarnessLoop? _loop;

    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_loop is not null)
        {
            await _loop.StopAsync(CancellationToken.None);
            _loop.Dispose();
        }
        _host.Dispose();
        _metrics.Dispose();
        Directory.Delete(_root, true);
    }

    // refused: another machine takes the red's lock after the board read, so only the start meets it.
    // read: another machine held it when the board was read. cut: a cut the analyst asked for.
    async Task<Pass> Pass(bool refused = false, bool read = false, bool cut = false)
    {
        var remote = Path.Combine(_root, "remote");
        Directory.CreateDirectory(remote);
        await Shell.Git(CancellationToken.None, remote, "init", "-q", "-b", "main");
        await Shell.Git(CancellationToken.None, remote, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "--allow-empty", "-m", "first");
        var head = (await Shell.Git(CancellationToken.None, remote, "rev-parse", "HEAD")).Trim();

        var options = new HarnessOptions
        {
            Machine = "box",
            Mode = HarnessMode.Live,
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = Fixture.Repo, Build = new BuildOptions { Solution = "App.sln" } }],
            Workers =
            {
                ["release-shop"] = new WorkerOptions
                {
                    Type = "Release", Priority = 10, Product = "Shop", Workflow = "release-shop.yml", Paths = "shop.paths", Suite = "test/Apps/{Product}/NSail.{Product}.E2E",
                    When = new WhenOptions { Schedule = new ScheduleCondition { Start = "0 2 * * *" } },
                },
                ["verify-main"] = new WorkerOptions { Type = "Verify", Priority = 20, Target = "main" },
                ["verify-pr"] = new WorkerOptions { Type = "Verify", Priority = 30, On = { ["Starting"] = [new ActionOptions { AddLabel = Gating }] } },
            },
        };
        var pr = new OpenPr(40, "app#2: a story", "story/app-2", "abcdef0123456789abcdef0123456789abcdef01", CiState.Pending, Fixture.Repo, Guid.NewGuid().ToString(), HeadRepo: Fixture.Repo);
        Dictionary<string, Func<object?[], object?>> Answers()
        {
            return new()
            {
                ["get_Name"] = _ => Fixture.Repo,
                ["get_DefaultBranch"] = _ => "main",
                ["RunningWorkflows"] = _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()),
                ["Head"] = _ => Task.FromResult(head),
                ["OpenPrs"] = _ => Task.FromResult<IReadOnlyList<OpenPr>>([pr]),
                ["Thread"] = _ => Task.FromResult<IReadOnlyList<PrNote>>([]),
                ["Login"] = _ => Task.FromResult("harness"),
                ["Releases"] = _ => Task.FromResult<IReadOnlyList<Release>>([]),
                ["LatestRelease"] = _ => Task.FromResult<Release?>(null),
                ["MergeOf"] = _ => Task.FromResult<Merge?>(null),
                ["PrsOf"] = _ => Task.FromResult<IReadOnlyList<PrRef>>([]),
                ["MainFailure"] = _ => Task.FromResult<CiFailure?>(null),
                ["Statuses"] = _ => Task.FromResult<IReadOnlyList<StatusMark>>([new(head, Markers.CutContext("shop"), true, DateTimeOffset.UtcNow)]),
            };
        }
        async Task<T> Stands<T>(object?[] args)
        {
            await Task.Delay(Timeout.Infinite, args.OfType<CancellationToken>().Single());
            throw new InvalidOperationException();
        }
        var jobsAnswers = Answers();
        jobsAnswers["Pr"] = Stands<PullRequest>;
        jobsAnswers["OpenPrs"] = Stands<IReadOnlyList<OpenPr>>;
        jobsAnswers["SetStatus"] = Stands<bool>;
        // The loop's first read alone is answered: a wake's second pass would take the place of the one looked at.
        var statuses = jobsAnswers["Statuses"];
        var asked = 0;
        jobsAnswers["Statuses"] = args => Interlocked.Increment(ref asked) == 1 ? statuses(args) : Stands<IReadOnlyList<StatusMark>>(args);
        var reads = new RepositorySet([(Stub<IRepository>.Make(Answers()), options.Repositories[0])]);
        var works = new RepositorySet([(Stub<IRepository>.Make(jobsAnswers), options.Repositories[0])]);

        var other = new LockHolder("dev2", "job", "Dev", DateTimeOffset.UtcNow, "zzzz");
        var locks = Stub<IStoryLock>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["Holders"] = _ => Task.FromResult<IReadOnlyDictionary<int, LockHolder>>(read ? new Dictionary<int, LockHolder> { [Red] = other } : []),
            ["Holder"] = args => Task.FromResult(read && args[0] is Red ? other : null),
            ["Named"] = _ => Task.FromResult<IReadOnlyDictionary<string, LockHolder>>(new Dictionary<string, LockHolder>()),
            ["TryAcquire"] = args => Task.FromResult(!((refused || read) && args[0] is Red)),
            ["Release"] = _ => Task.FromResult(true),
            ["Renew"] = _ => Task.FromResult(true),
        });

        _board.Add(Red, title: "Regression red on main (Shop)", stage: Stages.Review)
            .Comments.Add(new StoryComment(DateTimeOffset.UtcNow.AddHours(-3), $"Red.\n{ReleaseJob.FailedMarker} Shop.E2E.A -->", "harness"));
        _board.Add(Built, stage: Stages.Review);
        var workspace = new Workspace(Path.Combine(_root, "ws"), remote, null, 3, "Gru", "gru@example.com");
        var leases = new BuildLeases(3);
        var jobs = new JobContext(_board, works, new Dictionary<string, Workspace> { [Fixture.Repo] = workspace }, new NoAgent(), options, [], NullLoggerFactory.Instance, leases)
        {
            Pressure = new FixedPressure(null),
            Locks = locks,
        };
        _loop = new HarnessLoop(new SnapshotReader(_board, reads, locks, options), _board, locks, workspace, new JobHistory(Path.Combine(_root, "history")),
            new JobStats(null), jobs, leases, null!, Options.Create(options), _host, _metrics, new WatchState(null), new HarnessState(Path.Combine(_root, "state")),
            NullLogger<HarnessLoop>.Instance);
        if (cut) Assert.Null(await _loop.Cut("Shop"));
        await _loop.StartAsync(CancellationToken.None);
        for (var i = 0; i < 500 && _loop.Last is null; i++) await Task.Delay(20);
        var pass = Assert.IsType<Pass>(_loop.Last);
        Assert.Null(pass.Error);
        return pass;
    }

    static List<WorkKind> Took(Pass pass)
    {
        return pass.WouldTake.Select(i => i.Kind).Order().ToList();
    }

    [Fact]
    public async Task TheGatesStartInThePassWhoseSuiteWasRefused()
    {
        var pass = await Pass(refused: true);

        Assert.Contains(pass.Plan!.Items, i => i.Kind == WorkKind.Release && i.Story == Red);
        Assert.Equal([WorkKind.Gate, WorkKind.Main], _loop!.Running.Select(r => r.Item.Kind).Order());
        Assert.Equal(2, pass.Started.Count);
        Assert.DoesNotContain(HarnessLoop.GatesElsewhere, pass.Plan.Notes);
        Assert.Contains(Gating, _board.Cards[Built].Labels);
    }

    [Fact]
    public async Task ASuiteThatStartsStartsNoGateBesideIt()
    {
        var pass = await Pass();

        Assert.Equal((WorkKind.Release, (int?)Red), Assert.Single(_loop!.Running).Item is var taken ? (taken.Kind, taken.Story) : default);
        Assert.Single(pass.Started);
        Assert.Equal([WorkKind.Release], Took(pass));
        Assert.Single(pass.Plan!.Notes, HarnessLoop.GatesElsewhere);
        // A gate set aside leaves its story as it stands.
        Assert.DoesNotContain(Gating, _board.Cards[Built].Labels);
    }

    [Fact]
    public async Task ACutTheAnalystAskedForHoldsTheGatesOfThePassThatStartsIt()
    {
        var pass = await Pass(read: true, cut: true);

        Assert.Equal("the analyst's cut", Assert.Single(_loop!.Running).Item.Why);
        Assert.Single(pass.Started);
        Assert.Empty(Took(pass));
        Assert.Single(pass.Plan!.Notes, HarnessLoop.GatesElsewhere);
    }
}
