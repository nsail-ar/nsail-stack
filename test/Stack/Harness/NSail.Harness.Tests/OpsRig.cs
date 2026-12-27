// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NSail.Harness.Api;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// A whole Harness on one box with an Ops it reports to, over fakes: its settings file is the machine's
// (Settings), its Ops answers with what a test sets (Reply), and another rig on the same root is its restart.
// An analysis stands at its first reading of its story's stage, and a gate at its PR's, until let go.
sealed class OpsRig : HttpMessageHandler, IHttpClientFactory, IAsyncDisposable
{
    // Three build turns and five agents, a gate over PRs, an analyst and a release, with two conditions.
    public const string Settings = """
        {
          "Harness": {
            "Machine": "box", "Mode": "Live", "Agents": 5, "Builds": 3, "Browsers": 1,
            "Repositories": [{ "Name": "acme/app", "Build": { "Solution": "App.sln" } }],
            "Ops": { "Url": "https://ops.example.com", "Token": "t" },
            "Seats": { "ana": { "Prompt": "Analyze.", "Signature": "— Ana" } },
            "Conditions": {
              "cpu-free": { "Cpu": { "Below": 60 } },
              "night": { "Schedule": { "Start": "0 22 * * *", "End": "0 6 * * *" }, "Reachable": ["localhost:5432"] }
            },
            "Workers": {
              "analyze": { "Type": "Analyze", "Priority": 10, "Seat": "ana" },
              "verify-pr": { "Type": "Verify", "Priority": 20, "When": { "Use": ["cpu-free"] } },
              "release-shop": {
                "Type": "Release", "Priority": 30, "Enabled": false, "Product": "Shop", "Workflow": "release-shop.yml", "Paths": "shop.paths", "Suite": "test/Shop.E2E",
                "When": { "Schedule": { "Start": "0 2 * * *" } }
              },
              "watch": { "Type": "Watch", "Priority": 40, "Enabled": false, "Source": "prod" }
            }
          }
        }
        """;

    readonly HarnessMetrics _metrics = new();
    readonly FakeGitHub.Lifetime _host = new();
    readonly List<OpenPr> _prs = [];
    readonly TaskCompletionSource _gates = new(TaskCreationOptions.RunContinuationsAsynchronously);
    bool _started;

    public HarnessOptions Options { get; }
    public OpsSettings Ops { get; }
    public HarnessLoop Loop { get; }
    public OpsReporter Reporter { get; }
    public BuildLeases Leases { get; }
    public Workspace Workspace { get; }
    public JobContext Jobs { get; }
    public HarnessHandler Handler { get; }

    // When a hand's next act is made.
    public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
    public MemoryBoard Board { get; } = new();
    public JobHistory History { get; }
    public DevJobRunTests.Lines Log { get; } = new();

    // What Ops answers the next reports with.
    public string? Reply { get; set; }
    public HttpStatusCode Answers { get; set; } = HttpStatusCode.OK;
    public List<HarnessReport> Reports { get; } = [];

    public OpsRig(string root, Action<HarnessOptions>? machine = null, string? local = null)
    {
        var configuration = Files(root, local);
        Options = configuration.GetSection(HarnessOptions.Section).Get<HarnessOptions>()!;
        Options.WorkRoot = Path.Combine(root, "work");
        machine?.Invoke(Options);
        Options.Validate();
        Ops = new OpsSettings(Options, new Logger<OpsSettings>(Log), () => OpsSettings.TakesNow(configuration));
        Leases = new BuildLeases(Options.Builds);
        Workspace = new Workspace(Path.Combine(root, "ws"), "https://example.com/acme/app.git", null, Options.MostLanes, "Gru", "gru@example.com");
        var answers = new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => "acme/app",
            ["get_DefaultBranch"] = _ => "main",
            ["RunningWorkflows"] = _ => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>()),
            ["Head"] = _ => Task.FromResult(new string('a', 40)),
            ["OpenPrs"] = _ => Task.FromResult<IReadOnlyList<OpenPr>>([.. _prs]),
            ["Thread"] = _ => Task.FromResult<IReadOnlyList<PrNote>>([]),
            ["Login"] = _ => Task.FromResult("harness"),
            ["Releases"] = _ => Task.FromResult<IReadOnlyList<Release>>([]),
            ["LatestRelease"] = _ => Task.FromResult<Release?>(null),
            ["MergeOf"] = _ => Task.FromResult<Merge?>(null),
            ["MainFailure"] = _ => Task.FromResult<CiFailure?>(null),
            ["Statuses"] = _ => Task.FromResult<IReadOnlyList<StatusMark>>([]),
            ["Pr"] = Pr,
        };
        var repos = new RepositorySet([(Stub<IRepository>.Make(answers), Options.Repositories[0])]);
        var locks = Stub<IStoryLock>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["Holders"] = _ => Task.FromResult<IReadOnlyDictionary<int, LockHolder>>(new Dictionary<int, LockHolder>()),
            ["Holder"] = _ => Task.FromResult<LockHolder?>(null),
            ["Named"] = _ => Task.FromResult<IReadOnlyDictionary<string, LockHolder>>(new Dictionary<string, LockHolder>()),
            ["TryAcquire"] = _ => Task.FromResult(true),
            ["Release"] = _ => Task.FromResult(true),
            ["Renew"] = _ => Task.FromResult(true),
        });
        Jobs = new JobContext(Board, repos, new Dictionary<string, Workspace> { ["acme/app"] = Workspace }, new NoAgent(), Options, [], Log, Leases) { Pressure = new FixedPressure(null), Locks = locks };
        History = new JobHistory(Path.Combine(root, "history"));
        Loop = new HarnessLoop(new SnapshotReader(Board, repos, locks, Options), Board, locks, Workspace, History, new JobStats(null), Jobs, Leases,
            new LoadSamples(Options.LoadWindow), Microsoft.Extensions.Options.Options.Create(Options), _host, _metrics, new WatchState(null), new HarnessState(Path.Combine(root, "state"), new Logger<HarnessState>(Log), Options.Ops.Url), new Logger<HarnessLoop>(Log));
        Reporter = new OpsReporter(null!, Options, this, new OpsLedger(root, History), Board, Ops, Loop, new Logger<OpsReporter>(Log));
        Handler = new HarnessHandler(Loop, Options, History, null!, Leases, null!, null!, repos, null!, Jobs, Ops) { Now = () => Now };
        Board.StageRead = async (n, ct) =>
        {
            if (Loop.Running.Any(r => r.Item.Story == n)) await Task.Delay(Timeout.Infinite, ct);
            return Board.Cards[n].Stage;
        };
    }

    // The machine's files under the root, the shared one and its Local, as the host reads them.
    public static IConfigurationRoot Files(string root, string? local = null)
    {
        File.WriteAllText(Path.Combine(root, "appsettings.json"), Settings);
        if (local is not null) File.WriteAllText(Path.Combine(root, "appsettings.Local.json"), local);
        return new ConfigurationBuilder().SetBasePath(root).AddJsonFile("appsettings.json").AddJsonFile("appsettings.Local.json", optional: true).Build();
    }

    public static Dictionary<string, JsonElement> Changes(string json)
    {
        return JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!;
    }

    // One setting set by a hand through the API, at this moment where given.
    public Task<SettingInForce> Hand(string path, string? value, string? by = null, DateTimeOffset? at = null)
    {
        Now = at ?? Now;
        return Handler.Handle(new SetSetting { Path = path, Value = value is null ? null : JsonSerializer.Deserialize<JsonElement>(value), By = by });
    }

    // Why the API refuses it.
    public async Task<string> Refused(string path, string? value)
    {
        return Assert.Single((await Assert.ThrowsAsync<NSail.Problems.BusinessException>(() => Hand(path, value))).Issues).Message;
    }

    // A report posted, and what Ops answers to it taken: these settings, when each was set, and this act where given.
    public async Task<HarnessReport> Tick(string? settings = null, HarnessAct? act = null, params (string Path, DateTimeOffset Set)[] at)
    {
        if (settings is not null || act is not null)
        {
            Reply = JsonSerializer.Serialize(new HarnessReply { Settings = settings is null ? null : Changes(settings), SettingsAt = at.Length == 0 ? null : at.ToDictionary(a => a.Path, a => a.Set), Act = act }, JsonSerializerOptions.Web);
        }
        await Reporter.Tick(_ => Task.FromResult(new HarnessReport
        {
            Machine = "box",
            Status = new HarnessStatus { Repository = "acme/app", Machine = "box", Running = [], Paused = Loop.Paused, PausedBy = Loop.PausedBy, TakeNew = Loop.TakeNew },
        }), default);
        return Reports[^1];
    }

    // The setting as the last report carried it.
    public HarnessSetting Reported(string path)
    {
        return Reports[^1].Settings!.All().Single(s => s.Path == path);
    }

    public IReadOnlyList<string> Logged(string text)
    {
        lock (Log.Written) return [.. Log.Written.Select(l => l.Text).Where(l => l.Contains(text, StringComparison.Ordinal))];
    }

    public void Story(int n, string stage)
    {
        Board.Add(n, stage: stage);
    }

    // A story in review whose open PR no gate has judged.
    public void Ungated(int n)
    {
        Board.Add(n, stage: Stages.Review);
        _prs.Add(new OpenPr(n * 10, $"app#{n}: a story", $"story/app-{n}", $"{n:x40}", CiState.Pending, "acme/app", Guid.NewGuid().ToString(), HeadRepo: "acme/app"));
    }

    // The PRs' gates go on: each finds its PR closed and ends.
    public void LetGatesGo()
    {
        _prs.Clear();
        _gates.TrySetResult();
    }

    async Task<PullRequest> Pr(object?[] args)
    {
        await _gates.Task.WaitAsync(args.OfType<CancellationToken>().Single());
        return new PullRequest((int)args[0]!, "a story", false, "story/app-1", new string('b', 40), false);
    }

    // Starts the loop, and waits for a first pass.
    public async Task Start()
    {
        _started = true;
        await Loop.StartAsync(CancellationToken.None);
        await Until(() => Loop.Last is not null, "no first pass came");
    }

    // A pass begun after now, with what the settings are now.
    public async Task<Pass> NextPass()
    {
        var asked = DateTimeOffset.UtcNow;
        Loop.Wake();
        await Until(() => Loop.Last is { } last && last.At >= asked, "no pass came");
        Assert.Null(Loop.Last!.Error);
        return Loop.Last;
    }

    public static async Task Until(Func<bool> holds, string otherwise)
    {
        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(60);
        while (!holds())
        {
            if (DateTimeOffset.UtcNow > until) throw new TimeoutException(otherwise);
            await Task.Delay(20);
        }
    }

    HttpClient IHttpClientFactory.CreateClient(string name)
    {
        return new HttpClient(this, disposeHandler: false);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Reports.Add(JsonSerializer.Deserialize<HarnessReport>(await request.Content!.ReadAsStringAsync(cancellationToken), JsonSerializerOptions.Web)!);
        return new HttpResponseMessage(Answers) { Content = new StringContent(Reply ?? "") };
    }

    public async ValueTask DisposeAsync()
    {
        Board.StageRead = null;
        if (_started)
        {
            await Loop.StopAsync(CancellationToken.None);
            // Each job's end is written after it leaves the running ones: the root goes once all are.
            await Until(() => History.Jobs().All(j => j.Ended is not null), "a job's end was not recorded");
        }
        Loop.Dispose();
        Reporter.Dispose();
        _host.Dispose();
        _metrics.Dispose();
        Dispose();
    }
}
