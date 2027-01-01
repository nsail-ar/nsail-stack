// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using NSail.Harness.Agents;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Workers;

namespace NSail.Harness.Tests;

// Whether a story is live is what its tenant serves, not the newest cut: a release tagged a minute ago
// that the tenant has not rolled out yet is not walked, and a walk on the build that holds the story is.
public class QaLiveTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-qalive-" + Guid.NewGuid().ToString("N"));

    string Remote => Path.Combine(_root, "remote.git");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    // A tenant that tells its build only to a session its sign-in opened, as a product's does; one that
    // redirects answers its sign-in with a redirect carrying the session.
    sealed class Tenant(string serves, bool redirects = false) : HttpMessageHandler
    {
        public List<string> SignIns { get; } = [];
        public HashSet<string> Hosts { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Hosts.Add(request.RequestUri!.Host);
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/api/sign-in")
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                SignIns.Add(body);
                var signedIn = new HttpResponseMessage(body.Contains("\"ana\"", StringComparison.Ordinal) && body.Contains("\"p\\u0022w\"", StringComparison.Ordinal) ? redirects ? HttpStatusCode.Found : HttpStatusCode.OK : HttpStatusCode.Unauthorized);
                if (signedIn.StatusCode != HttpStatusCode.Unauthorized) signedIn.Headers.Add("Set-Cookie", ["session=abc; path=/; httponly", "theme=dark; path=/"]);
                return signedIn;
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            if (request.Headers.TryGetValues("Cookie", out var cookies) && cookies.Any(c => c.Contains("session=abc", StringComparison.Ordinal)))
            {
                response.Headers.Add("X-App-Version", serves);
            }
            return response;
        }
    }

    // A walker that says the story works, and keeps the prompt it was given.
    sealed class Walker : IAgent
    {
        public string? Prompt { get; private set; }

        // How a walk its clock ended comes back: with no report.
        public bool Late { get; init; }

        // How one that wrote no report ended, when it is not by its clock.
        public AgentResult? Ends { get; init; }

        public string Driver => "test";

        public async Task<AgentResult> Run(AgentRun run, CancellationToken ct)
        {
            Prompt = run.Prompt;
            if (Late) return new AgentResult(-1, true, null, false, null);
            if (Ends is not null) return Ends;
            await File.WriteAllTextAsync(Path.Combine(run.WorkDir, ".qa", "report.md"), "VERDICT: ok\nIt does what the story says.", ct);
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

    static ProductOptions Shop(LiveSignInOptions? signIn = null)
    {
        return new ProductOptions
        {
            Name = "Shop", Labels = ["area:shop"], Default = true, Tenant = "https://shop.test",
            UserVariable = "QA_USER", PasswordVariable = "QA_PASSWORD_SHOP",
            Live = new LiveOptions
            {
                Tag = "shop/v", Header = "X-App-Version", Url = "https://shop.test/api/session",
                SignIn = signIn ?? new LiveSignInOptions { Url = "https://shop.test/api/sign-in", Body = "{\"identity\":\"{user}\",\"credential\":\"{password}\"}" },
            },
        };
    }

    // main: a release `shop/v1.0.0`, then the story's merge and `shop/v1.1.0` cut on it — the newest tag holds the story.
    // Carried: a release branch off `shop/v1.0.0` with a fix of its own cut as `shop/v1.0.1`, then the merge
    // cherry-picked onto it and `shop/v1.0.2` cut there.
    // On a line: the story was fixed on `release/shop/1.0`, off `shop/v1.0.0`, and `shop/v1.0.1` cut there; main's
    // merge is its carry.
    async Task<string> Released(bool carried = false, bool onLine = false)
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await Shell.Git(seed, "checkout", "-q", "-b", "main");
        await File.WriteAllTextAsync(Path.Combine(seed, ".gitignore"), ".qa/\n");
        await Shell.Git(seed, "add", ".gitignore");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "first");
        await Shell.Git(seed, "tag", "shop/v1.0.0");
        await File.WriteAllTextAsync(Path.Combine(seed, "story.txt"), "the story\n");
        await Shell.Git(seed, "add", "story.txt");
        await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "nsail#1 (#5)");
        await Shell.Git(seed, "tag", "shop/v1.1.0");
        var merge = (await Shell.Run("git", ["rev-parse", "HEAD"], seed)).Output.Trim();
        if (carried)
        {
            await Shell.Git(seed, "checkout", "-q", "-b", "release/shop/1", "shop/v1.0.0");
            await File.WriteAllTextAsync(Path.Combine(seed, "fix.txt"), "a fix of the release's own\n");
            await Shell.Git(seed, "add", "fix.txt");
            await Shell.Git(seed, "-c", "user.name=r", "-c", "user.email=r@example.com", "commit", "-q", "-m", "nsail#2 (#6)");
            await Shell.Git(seed, "tag", "shop/v1.0.1");
            await Shell.Git(seed, "-c", "user.name=r", "-c", "user.email=r@example.com", "cherry-pick", "-x", merge);
            await Shell.Git(seed, "tag", "shop/v1.0.2");
            await Shell.Git(seed, "push", "-q", "origin", "release/shop/1");
        }
        if (onLine)
        {
            await Shell.Git(seed, "checkout", "-q", "-b", "release/shop/1.0", "shop/v1.0.0");
            await File.WriteAllTextAsync(Path.Combine(seed, "story.txt"), "the story\n");
            await Shell.Git(seed, "add", "story.txt");
            await Shell.Git(seed, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "nsail#1 (#4)");
            await Shell.Git(seed, "tag", "shop/v1.0.1");
            _onLine = (await Shell.Run("git", ["rev-parse", "HEAD"], seed)).Output.Trim();
            await Shell.Git(seed, "push", "-q", "origin", "release/shop/1.0");
        }
        await Shell.Git(seed, "push", "-q", "origin", "main", "--tags");
        return merge;
    }

    string? _onLine;

    async Task<(JobOutcome Outcome, MemoryBoard Board, Walker Walker, string Log)> Walk(Tenant tenant, ProductOptions? shop = null, bool carried = false, bool onLine = false, Action<HarnessOptions, MemoryBoard>? arrange = null, bool late = false, AgentResult? ends = null)
    {
        var merge = await Released(carried, onLine);
        var board = new MemoryBoard();
        board.Add(1, stage: Stages.Released, labels: ["area:shop"]);
        var options = new HarnessOptions
        {
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Variables = { ["QA_USER"] = "ana", ["QA_PASSWORD_SHOP"] = "p\"w" },
            Seats = { ["qa"] = new AgentOptions { Signature = "— QA", Model = "m", Prompt = "walk __STORY__\n__LIVE__\n__TENANTS__" } },
            Workers = { ["test"] = new WorkerOptions { Type = "Test", Seat = "qa" } },
            Products = { ["shop"] = shop ?? Shop() },
        };
        arrange?.Invoke(options, board);
        var repo = new DevJobRunTests.FileRepository(Remote) { Landed = new Merge(merge, DateTimeOffset.UtcNow.AddHours(-1)) };
        if (_onLine is { } fixedThere) repo.Merged.Add(new PrRef(4, "nsail#1: the story", "story/nsail-1", DateTimeOffset.UtcNow.AddHours(-2), "acme/app", fixedThere, "release/shop/1.0"));
        var workspace = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "QA", "qa@example.com");
        var walker = new Walker { Late = late, Ends = ends };
        var ctx = new JobContext(board, new RepositorySet([(repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [repo.Name] = workspace },
            walker, options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
        var job = new QaJob(new WorkItem(WorkKind.Qa, 1, null, "rest", "rest", Worker: "test"), ctx, new JobHistory(Path.Combine(_root, "history")), tenant);
        var log = Path.Combine(_root, "qa-1.log");
        var outcome = await job.Run(1, log, CancellationToken.None);
        return (outcome, board, walker, await File.ReadAllTextAsync(log));
    }

    // nsail#4355: the cut holding the story is tagged, the tenant still serves the build before it.
    [Fact]
    public async Task ATenantStillServingTheBuildBeforeTheStorysCutIsNotLiveAndNoWalkerIsSeated()
    {
        var (outcome, board, walker, log) = await Walk(new Tenant("1.0.0"));

        Assert.Equal("NotLive", outcome.Event);
        Assert.Equal("", outcome.Report);
        Assert.False(outcome.Failed);
        Assert.Null(walker.Prompt);
        Assert.Contains("not live on Shop yet (it runs shop/v1.0.0)", log);
        Assert.Equal(Stages.Released, board.Cards[1].Stage);
        Assert.Empty(board.Cards[1].Comments);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
    }

    [Fact]
    public async Task ATenantServingTheStorysBuildIsWalkedAndTheWalkerIsToldWhatItServes()
    {
        var tenant = new Tenant("1.1.0");

        var (outcome, board, walker, _) = await Walk(tenant);

        Assert.Equal("Ok", outcome.Event);
        Assert.Contains("Shop test runs shop/v1.1.0: this story is in it: yes", walker.Prompt);
        Assert.Equal(Stages.Qa, board.Cards[1].Stage);
        Assert.Contains("{\"identity\":\"ana\",\"credential\":\"p\\u0022w\"}", tenant.SignIns);
    }

    [Fact]
    public async Task AWalkItsClockEndedIsOutOfTimeAndKeepsItsStoryUntilTheNextCut()
    {
        var (outcome, board, _, _) = await Walk(new Tenant("1.1.0"), late: true);

        Assert.Equal("NoVerdict", outcome.Event);
        Assert.Same(JobEnding.WalkOutOfTime, JobEnding.Of(outcome, WorkKind.Qa));
        Assert.Equal(EndingWait.Cut, JobEnding.WalkOutOfTime.Waits);
        Assert.True(QaJob.WaitsForTheCut(outcome));
        Assert.DoesNotContain(WorkerTypes.All["Test"].Defaults["NoVerdict"], a => a.AddLabel is not null);
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
    }

    [Fact]
    public async Task AWalkThatUsedAllItsTurnsSaysSo()
    {
        var (outcome, _, _, _) = await Walk(new Tenant("1.1.0"), ends: new AgentResult(1, false, null, false, null) { TurnsSpent = true });

        Assert.Equal("NoVerdict", outcome.Event);
        Assert.Contains("El walker gastó todos sus turnos.", outcome.Report);
        Assert.DoesNotContain("exit 1", outcome.Report);
    }

    // The walker's API failed the walk: it ends on the provider, says so as any seat does, once, and the story waits
    // where it was. One whose process left no result is a walk with no verdict.
    [Fact]
    public async Task AWalkTheAgentsApiEndedEndsOnTheProviderAndIsSaidOnceUntilASeatGetsPastIt()
    {
        MemoryBoard? board = null;
        var standing = $"The review of PR #5 ended on the provider on another: the agent's API did not answer. — harness\n{Markers.ProviderEnded(Markers.FailedApi)}\n{Markers.Uncounted}";
        var down = new AgentResult(1, false, null, false, "API Error", new AgentApiFailure(529));

        var e = await Assert.ThrowsAsync<AgentApiException>(() => Walk(new Tenant("1.1.0"), ends: down, arrange: (_, b) => board = b));

        Assert.NotNull(HarnessLoop.ProviderWait(e));
        Assert.Equal(Stages.Released, board!.Cards[1].Stage);
        Assert.Contains("The QA walk ended on the provider", Assert.Single(board.Cards[1].Comments).Body);

        Dispose();
        await Assert.ThrowsAsync<AgentApiException>(() => Walk(new Tenant("1.1.0"), ends: down, arrange: (_, b) => (board = b).Cards[1].Comments.Add(new StoryComment(DateTimeOffset.UtcNow.AddHours(-1), standing, "harness", 1))));
        Assert.Equal(standing, Assert.Single(board.Cards[1].Comments).Body);

        Dispose();
        var (silent, _, _, _) = await Walk(new Tenant("1.1.0"), ends: new AgentResult(137, false, null, false, null, new AgentApiFailure(null, 137)));
        Assert.Equal("NoVerdict", silent.Event);
    }

    // A story of a release that has a ring is walked at the ring, by the job as by the pass: the walker is given
    // that address and no other of the product. One a clone cannot prove goes to the test tenant.
    [Theory]
    [InlineData(null, "ring.shop.test")]
    [InlineData(Labels.WalkOnTest, "shop.test")]
    [InlineData(null, "ring.shop.test", "area:kit")]
    public async Task AStoryOfAReleaseWithARingIsWalkedThereUnlessItIsTheTestTenants(string? label, string host, string area = "area:shop")
    {
        var tenant = new Tenant("1.1.0");
        var shop = Shop();
        (shop.Ring, shop.Default) = (new RingOptions { Domain = "shop.test" }, false);

        var (outcome, _, walker, log) = await Walk(tenant, shop, arrange: (options, board) =>
        {
            options.Board.ReleaseLabel = "release";
            options.Workers["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop", Workflow = "release-shop.yml", Paths = "shop.paths" };
            var version = board.Plan("shop/v1.1.0").Number;
            board.Cards[1].Milestone = version;
            if (label is not null) board.Cards[1].Labels.Add(label);
            // One of no product goes where its release does, and not to the default one.
            options.Products["clinic"] = new ProductOptions { Name = "Clinic", Labels = ["area:clinic"], Default = true, Tenant = "https://clinic.test", Live = new LiveOptions { Tag = "clinic/v", TagOnly = true } };
            board.Cards[1].Labels.Remove("area:shop");
            board.Cards[1].Labels.Add(area);
            var release = board.Add(9, "Shop 1.1", stage: Stages.InProgress, labels: ["release", "area:shop"]);
            release.Milestone = version;
            release.Comments.Add(new StoryComment(DateTimeOffset.UtcNow.AddMinutes(-1), $"Built.\n{Markers.ReleaseBuilt("shop/v1.1.0-rc.1", "abcdef1")}", "harness"));
            release.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Its ring.\n{Markers.ReleaseRing("https://ring.shop.test", "shop/v1.1.0-rc.1")}", "harness"));
        });

        Assert.Equal("Ok", outcome.Event);
        Assert.Equal([host], tenant.Hosts);
        Assert.Contains($"Shop: https://{host} — user `ana`", walker.Prompt);
        Assert.Equal(label is null, log.Contains("Shop is walked on the ring of release app#9, https://ring.shop.test", StringComparison.Ordinal));
        Assert.Contains(label is null ? "Shop's release under test runs shop/v1.1.0 at https://ring.shop.test: this story is in it: yes" : "Shop test runs shop/v1.1.0: this story is in it: yes", walker.Prompt);
    }

    // nsail#4749: a cut from a release branch carries the story as a cherry-pick naming main's merge, never the merge itself.
    [Fact]
    public async Task ATenantServingAReleaseBranchCutThatCarriesTheStorysMergeIsWalked()
    {
        var (outcome, board, walker, _) = await Walk(new Tenant("1.0.2"), carried: true);

        Assert.Equal("Ok", outcome.Event);
        Assert.Contains("Shop test runs shop/v1.0.2: this story is in it: yes", walker.Prompt);
        Assert.Equal(Stages.Qa, board.Cards[1].Stage);
    }

    // The patch holds the merge into its line's branch, and neither the carry on main nor a pick naming it.
    [Theory]
    [InlineData("1.0.1", "Ok")]
    [InlineData("1.1.0", "Ok")]
    [InlineData("1.0.0", "NotLive")]
    public async Task AStoryFixedOnALineIsLiveOnThePatchThatHoldsItsMergeThereAndOnAVersionThatHoldsItsCarry(string serves, string walked)
    {
        var (outcome, _, _, _) = await Walk(new Tenant(serves), onLine: true);

        Assert.Equal(walked, outcome.Event);
    }

    // A release branch's cut past the fork and before the pick: its own commits are read and none names the merge.
    [Fact]
    public async Task ATenantServingAReleaseBranchCutWithoutTheStoryIsNotLive()
    {
        var (outcome, _, walker, log) = await Walk(new Tenant("1.0.1"), carried: true);

        Assert.Equal("NotLive", outcome.Event);
        Assert.Null(walker.Prompt);
        Assert.Contains("not live on Shop yet (it runs shop/v1.0.1)", log);
    }

    [Fact]
    public async Task ASignInThatRedirectsOpensItsSessionOnTheRedirect()
    {
        var (outcome, _, walker, _) = await Walk(new Tenant("1.1.0", redirects: true));

        Assert.Equal("Ok", outcome.Event);
        Assert.Contains("Shop test runs shop/v1.1.0: this story is in it: yes", walker.Prompt);
    }

    // A tenant whose sign-in fails says no build: the story is not walked, and the log says why.
    [Fact]
    public async Task ATenantThatSaysNoBuildIsNotLiveAndTheLogSaysWhy()
    {
        var shop = Shop(new LiveSignInOptions { Url = "https://shop.test/api/sign-in", Body = "{\"identity\":\"{user}\",\"credential\":\"wrong\"}" });

        var (outcome, _, walker, log) = await Walk(new Tenant("1.1.0"), shop);

        Assert.Equal("NotLive", outcome.Event);
        Assert.Null(walker.Prompt);
        Assert.Contains("Shop says no build: its sign-in answered 401", log);
        Assert.Contains("not live on Shop yet (it runs nothing it says)", log);
    }

    // A tenant that cannot say its build is declared tag-only: taken at the newest cut, and every walk's log says so.
    [Fact]
    public async Task ATagOnlyProductIsReadAtItsNewestTagAndTheLogSaysSo()
    {
        var tenant = new Tenant("1.0.0");
        var shop = new ProductOptions
        {
            Name = "Shop", Labels = ["area:shop"], Default = true, Tenant = "https://shop.test",
            Live = new LiveOptions { Tag = "shop/v", TagOnly = true },
        };

        var (outcome, _, walker, log) = await Walk(tenant, shop);

        Assert.Equal("Ok", outcome.Event);
        Assert.Contains("Shop read at newest tag (no header)", log);
        Assert.Contains("Shop test does not say which build it serves; its newest cut is shop/v1.1.0: this story is in it: yes", walker.Prompt);
        Assert.Empty(tenant.SignIns);
    }

    [Fact]
    public void TheSignInsBodyCarriesTheWalkersValuesAsJson()
    {
        Assert.Equal("{\"u\":\"ana\",\"p\":\"a\\u0022b\\\\c\"}", TenantBuild.Fill("{\"u\":\"{user}\",\"p\":\"{password}\"}", "ana", "a\"b\\c"));
    }

    [Fact]
    public void OnlyTheProductsTheStoryNamesHoldItBack()
    {
        var shop = Shop();
        var clinic = new ProductOptions { Name = "Clinic", Labels = ["area:clinic"], Live = new LiveOptions { Tag = "clinic/v", Header = "X-App-Version" } };
        var site = new ProductOptions { Name = "Site", Labels = ["area:site"], Live = new LiveOptions { Tag = "site/v", TagOnly = true } };

        Assert.Null(QaJob.Behind([(shop, "yes"), (clinic, "no")], shop, new HashSet<string> { "area:shop" }));
        Assert.Same(clinic, QaJob.Behind([(shop, "yes"), (clinic, "no")], shop, new HashSet<string> { "area:shop", "area:clinic" }));
        Assert.Same(shop, QaJob.Behind([(shop, "unknown")], shop, new HashSet<string> { "area:shop" }));
        Assert.Null(QaJob.Behind([(site, "unknown")], site, new HashSet<string> { "area:site" }));
    }
}
