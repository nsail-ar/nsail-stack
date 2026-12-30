// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Agents;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Watching;
using NSail.Harness.Workers;
using static NSail.Harness.Tests.ReleaseIssueTests;

namespace NSail.Harness.Tests;

// A release from its first build to its closed issue, by the harness's own loop: each turn is another harness, with
// nothing in memory nor in its history, that plans, takes the locks, runs the jobs and is stopped as soon as the board
// says what the turn was for. What is not the harness is held here: the board and the code host in memory over a real
// git remote, Ops behind its real client, the tenants' answers, the walker's verdicts, the publishing workflow's tags
// and the merge of the fix. The tags read as shipped are kept for the process (SnapshotReader.Shipped), so each life has
// a version no other test publishes.
// In JobLimitTests' collection: that class counts the jobs every loop of the process ends.
[Collection(nameof(JobLimitTests))]
public sealed class ReleaseLifeTests
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(90);

    // The walks by the story each was given: its verdict, a story told to fail once failing the first time.
    sealed class Walker : IAgent
    {
        public HashSet<int> FailsOnce { get; } = [];

        // `41 https://…` for each walk, in order: the story and the tenant its prompt names (`walk 41 Shop: https://… — …`).
        public List<string> Walks { get; } = [];

        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            var asked = run.Prompt.Split(' ');
            lock (Walks) Walks.Add($"{asked[1]} {asked[3]}");
            var bug = FailsOnce.Remove(int.Parse(asked[1], System.Globalization.CultureInfo.InvariantCulture));
            await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".qa", "report.md"), bug ? "VERDICT: bug\nThe price is not kept." : "VERDICT: ok\nIt does what the story says.", ct);
            return new AgentResult(0, false, null, false, null);
        }

        public Task<IReadOnlyDictionary<string, string>> ScriptEnvironment(string name, string workDir, CancellationToken ct)
        {
            return Task.FromResult<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>());
        }

        public (bool Refused, DateTimeOffset? Until) Quota(string output)
        {
            return (false, null);
        }
    }

    // Each host answers the build it runs: a ring, and with `None` the test tenant, what Ops last put there.
    sealed class Tenants(RingOps ops, int ring) : HttpMessageHandler
    {
        // What the test tenant runs of the plain versions.
        public string Test { get; set; } = "1.0.0";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var at = request.RequestUri!.Host == "test.shop.test" ? 0 : 7;
            var runs = at == ring ? ops.Rings.GetValueOrDefault(("shop", at))?.Version : at == 0 ? Test : null;
            var response = new HttpResponseMessage(runs is null ? HttpStatusCode.NotFound : HttpStatusCode.OK);
            if (runs is not null) response.Headers.Add("X-App-Version", runs);
            return Task.FromResult(response);
        }
    }

    sealed class Life : IDisposable
    {
        readonly RingRig _rig;
        int _turn;

        public Life(RingRig rig, RingMode mode)
        {
            _rig = rig;
            Tenants = new Tenants(rig.Ops, mode == RingMode.None ? 0 : 7);
            var o = rig.Rig.Options;
            o.Mode = HarnessMode.Live;
            (o.IdlePollSeconds, o.BusyFloorSeconds) = (1, 1);
            o.Seats["qa"] = new AgentOptions { Signature = "— QA", Model = "m", Prompt = "walk __ISSUE__ __TENANTS__" };
            var release = o.Workers["release"];
            (release.When, release.Rehearse) = (new WhenOptions(), null);
            o.Workers.Clear();
            o.Workers["release"] = release;
            o.Workers["test"] = new WorkerOptions { Type = "Test", Seat = "qa", Priority = 10 };
            o.Workers["epics-done"] = new WorkerOptions
            {
                Type = "UpdateBoard", Priority = 121, Filter = new FilterOptions { Status = "!Closed", SubIssues = ">0", EpicDone = true },
                On = { ["Executed"] = [new ActionOptions { MoveTo = Stages.Closed }, new ActionOptions { Close = true }] },
            };
            var shop = o.Products["shop"];
            o.Products.Remove("clinic");
            shop.Default = true;
            shop.Live = new LiveOptions { Tag = "shop/v", Header = "X-App-Version" };
        }

        public Walker Walker { get; } = new();

        public Tenants Tenants { get; }

        MemoryBoard Board => _rig.Rig.Board;

        // A harness that starts, passes until the board says so, and stops.
        public async Task Turn(string what, Func<bool> done)
        {
            var o = _rig.Rig.Options;
            var home = Path.Combine(_rig.Rig.Root, $"turn-{++_turn}");
            var repos = new RepositorySet([(_rig.Rig.Repo, o.Repositories[0]), (_rig.Rig.LibRepo, o.Repositories[1])]);
            var workspace = new Workspace(Path.Combine(_rig.Rig.Root, "ws"), _rig.Rig.Remote, null, 3, "Gru", "gru@example.com");
            var leases = new BuildLeases(1);
            var history = new JobHistory(Path.Combine(home, "history"));
            var jobs = new JobContext(Board, repos, new Dictionary<string, Workspace> { [_rig.Rig.Repo.Name] = workspace, [RedRig.Lib] = workspace }, Walker, o, [], NullLoggerFactory.Instance, leases)
            {
                Pressure = new FixedPressure(null), Locks = _rig.Locks, Rings = _rig.Ops.Client(o.Ops),
            };
            var log = new DevJobRunTests.Lines();
            using var host = new FakeGitHub.Lifetime();
            using var metrics = new HarnessMetrics();
            using var loop = new HarnessLoop(new SnapshotReader(Board, repos, _rig.Locks, o), Board, _rig.Locks, workspace, history, new JobStats(null), jobs, leases, null!, Options.Create(o), host, metrics,
                new WatchState(null), new HarnessState(Path.Combine(home, "state")), log.CreateLogger<HarnessLoop>()) { Tenants = new LiveBuilds(jobs, history, Tenants) };
            await loop.StartAsync(CancellationToken.None);
            var until = DateTimeOffset.UtcNow + Patience;
            while (!Said(done) && DateTimeOffset.UtcNow < until) await Task.Delay(50);
            var last = loop.Last;
            await loop.StopAsync(CancellationToken.None);
            Assert.True(done(), $"{what}\nerror: {last?.Error}\nplan: {string.Join("\n  ", last?.Plan?.Items.Select(i => i.ToString()) ?? [])}\nnotes: {string.Join("\n  ", last?.Plan?.Notes ?? [])}\nissue: {string.Join("\n  ", _rig.Release.Comments.Select(c => c.Body.ReplaceLineEndings(" ")))}\nOps: {string.Join(", ", _rig.Ops.Calls.TakeLast(6))}\nlog: {string.Join("\n  ", log.Written.TakeLast(20).Select(l => l.Text))}");
        }

        // The loop writes the board while it is read here.
        static bool Said(Func<bool> done)
        {
            try
            {
                return done();
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        // The workflow was pressed this many times, and the issue says each.
        public bool Pressed(int times)
        {
            return _rig.Rig.Repo.Dispatched.Count == times && _rig.Release.Comments.Count(c => Markers.ReleaseDispatchedOf(c.Body) is not null) == times;
        }

        public bool Says(string marker)
        {
            return _rig.Release.Comments.Any(c => c.Body.Contains(marker, StringComparison.Ordinal));
        }

        public void Dispose()
        {
            Tenants.Dispose();
            _rig.Dispose();
        }
    }

    // Its milestone is changed for another version's while the ring of its first build is made, with one more story landed
    // since. Then three stories, one of them returned by its walk, and a fourth only the test tenant proves.
    [FactOn("linux")]
    public async Task AReleaseIsBuiltWalkedOnItsRingFixedOnItsLinePublishedAndClosed()
    {
        const string before = "shop/v7.1.0-rc.1", rc1 = "shop/v7.3.0-rc.1", rc2 = "shop/v7.3.0-rc.2", version = "shop/v7.3.0", line = "release/shop/7.3";
        var rig = await RingedRig();
        using var life = new Life(rig, RingMode.Own);
        var board = rig.Rig.Board;
        foreach (var n in new[] { 41, 42, 43 }) await Lands(rig.Rig, n);
        board.Cards[43].Labels.Add(Labels.WalkOnTest);
        var issue = Issue(rig.Rig, "shop/v7.1", scope: [41, 42, 43]);
        life.Walker.FailsOnce.Add(42);

        await life.Turn("the first build is pressed", () => life.Pressed(1));
        var old = Pressed(issue);
        await rig.Rig.Released(before, old);
        await life.Turn("the first build is said", () => life.Says(Markers.ReleaseBuilt(before, old)));
        await life.Turn("its stories go to their walk", () => life.Says(Markers.BuildShipped(before, [41, 42, 43])));
        await life.Turn("its ring is asked for", () => rig.Words == "asked");

        await Lands(rig.Rig, 44);
        var left = issue.Milestone!.Value;
        foreach (var n in new[] { 7, 41, 42, 43, 44 }) board.Cards[n].Milestone = board.Titled("shop/v7.3").Number;
        await board.CloseMilestone(left);
        rig.Ops.Land(7);
        await life.Turn("the other version is said and its ring's removal asked for", () => life.Says(Markers.ReleaseOther(before)) && rig.Ops.Filed.Count == 2);
        rig.Ops.Land(7);
        await life.Turn("the new version's rc.1 is pressed and the ring is over", () => life.Pressed(2) && !rig.Locks.Held.ContainsKey("ring-shop-7"));
        var first = Pressed(issue);
        Assert.NotEqual(old, first);
        Assert.Equal($"{{ tested_sha = {first}, version = 7.3.0-rc.1 }}", rig.Rig.Repo.Dispatched[^1].Inputs);
        await rig.Rig.Released(rc1, first);
        await life.Turn("rc.1 is said", () => life.Says(Markers.ReleaseBuilt(rc1, first)));
        await life.Turn("its stories go to their walk", () => life.Says(Markers.BuildShipped(rc1, [41, 42, 43, 44])));
        await life.Turn("its ring is asked for", () => rig.Words == "asked gone asked");
        Assert.Empty(life.Walker.Walks);
        rig.Ops.Land(7);
        await life.Turn("its ring is up", () => rig.Words == "asked gone asked up");
        await life.Turn("the three are walked", () => board.Cards[41].ClosedAt is not null && board.Cards[44].ClosedAt is not null && board.Cards[42].Stage == Stages.Analyze);
        Assert.Equal([$"41 {RingUrl}", $"42 {RingUrl}", $"44 {RingUrl}"], life.Walker.Walks.Order());
        Assert.Equal(Stages.Released, board.Cards[43].Stage);

        board.Cards[42].Stage = Stages.Ready;
        var tip = await FixedOnTheLine(rig.Rig, 42, line: line);
        await life.Turn("rc.2 is pressed", () => life.Pressed(3));
        Assert.Equal(tip, Pressed(issue));
        await rig.Rig.Released(rc2, tip);
        await life.Turn("rc.2 is said", () => life.Says(Markers.ReleaseBuilt(rc2, tip)));
        await life.Turn("only the fixed one goes to its walk", () => life.Says(Markers.BuildShipped(rc2, [42])));
        await life.Turn("the ring is asked to run rc.2", () => rig.Words == "asked gone asked up asked");
        Assert.Equal(3, life.Walker.Walks.Count);
        rig.Ops.Land(7);
        await life.Turn("the ring runs rc.2 and the fix is walked", () => board.Cards[42].ClosedAt is not null);
        await life.Turn("the ring's removal is asked for", () => rig.Ops.Filed.Count == 5);
        rig.Ops.Land(7);
        await life.Turn("the version is pressed and the ring is over", () => life.Pressed(4) && !rig.Locks.Held.ContainsKey("ring-shop-7"));

        Assert.Equal($"{{ tested_sha = {tip}, version = 7.3.0 }}", rig.Rig.Repo.Dispatched[^1].Inputs);
        await rig.Rig.Released(version, tip);
        await life.Turn("the version is said and stamped", () => life.Says(Markers.ReleasePublished) && life.Says(Markers.ReleaseStamped));
        Assert.Null(issue.ClosedAt);
        Assert.Equal(4, life.Walker.Walks.Count);
        life.Tenants.Test = "7.3.0";
        await life.Turn("the last one is walked on the test tenant", () => board.Cards[43].ClosedAt is not null);
        await life.Turn("the release is closed", () => issue.ClosedAt is not null);

        Assert.Equal([$"42 {RingUrl}", "43 https://test.shop.test"], life.Walker.Walks.Skip(3));
        Assert.Equal(["make shop/7 7.1.0-rc.1", "remove shop/7", "make shop/7 7.3.0-rc.1", "update shop/7 7.3.0-rc.2", "remove shop/7"], rig.Ops.Filed);
        Assert.Equal("asked gone asked up asked up gone", rig.Words);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseOther(before), StringComparison.Ordinal));
        Assert.Equal(4, rig.Rig.Repo.Dispatched.Count);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        Assert.Empty(rig.Locks.Held);
    }

    // With no ring of its own the release is walked on the test tenant, build by build, `walk-on-test` or not.
    [FactOn("linux")]
    public async Task AReleaseWithNoRingOfItsOwnIsWalkedOnTheTestTenantPublishedAndClosed()
    {
        const string rc1 = "shop/v7.2.0-rc.1", version = "shop/v7.2.0";
        var rig = await RingedRig(new RingOptions { Mode = RingMode.None });
        using var life = new Life(rig, RingMode.None);
        var board = rig.Rig.Board;
        rig.Ops.Rings[("shop", 0)] = new RingOps.Ring { Version = "1.0.0", Asked = "1.0.0", Act = "Update", State = "Done" };
        foreach (var n in new[] { 41, 43 }) await Lands(rig.Rig, n);
        board.Cards[43].Labels.Add(Labels.WalkOnTest);
        var issue = Issue(rig.Rig, "shop/v7.2", scope: [41, 43]);

        await life.Turn("rc.1 is pressed", () => life.Pressed(1));
        var built = Pressed(issue);
        await rig.Rig.Released(rc1, built);
        await life.Turn("rc.1 is said, its stories stand and the test tenant is asked to run it", () => life.Says(Markers.BuildShipped(rc1, [41, 43])) && rig.Words == "asked");
        Assert.Empty(life.Walker.Walks);
        rig.Ops.Land(0);
        await life.Turn("both are walked", () => board.Cards[41].ClosedAt is not null && board.Cards[43].ClosedAt is not null);
        await life.Turn("the version is pressed", () => life.Pressed(2));
        await rig.Rig.Released(version, built);
        await life.Turn("the version is said and the release closed", () => issue.ClosedAt is not null);

        Assert.Equal([$"{{ tested_sha = {built}, version = 7.2.0-rc.1 }}", $"{{ tested_sha = {built}, version = 7.2.0 }}"], rig.Rig.Repo.Dispatched.Select(d => d.Inputs));
        Assert.Equal(["41 https://test.shop.test", "43 https://test.shop.test"], life.Walker.Walks.Order());
        Assert.Equal(["update shop/test 7.2.0-rc.1"], rig.Ops.Filed);
        Assert.Equal("asked up", rig.Words);
        Assert.Empty(rig.Locks.Held);
    }
}
