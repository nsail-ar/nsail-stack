// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.Agents;
using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// A pass reads each tenant once for all the walks it plans, and plans a walk only on a build that holds its
// story: one waiting for a build starts no job, and the plan's notes say what each product waits for.
public sealed class LiveBuildsTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "harness-livebuilds-" + Guid.NewGuid().ToString("N"));
    readonly MemoryBoard _board = new();
    readonly Tenants _tenants = new();
    DevJobRunTests.FileRepository _repo = null!;
    JobHistory _history = null!;
    string _first = "";
    string _second = "";

    string Remote => Path.Combine(_root, "remote.git");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    // Each tenant by its host: the build it serves, or none when it does not answer. Shop tells it only to
    // a session its sign-in opened.
    sealed class Tenants : HttpMessageHandler
    {
        public Dictionary<string, string?> Serve { get; } = [];
        public List<string> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var host = request.RequestUri!.Host;
            Asked.Add($"{request.Method} {host}{request.RequestUri.AbsolutePath}");
            if (Serve.GetValueOrDefault(host) is not { } serves) throw new HttpRequestException("Connection refused");
            if (request.Method == HttpMethod.Post)
            {
                var body = await request.Content!.ReadAsStringAsync(ct);
                var ok = body.Contains("\"ana\"", StringComparison.Ordinal) && body.Contains("\"p\\u0022w\"", StringComparison.Ordinal);
                var signedIn = new HttpResponseMessage(ok ? HttpStatusCode.OK : HttpStatusCode.Unauthorized);
                if (ok) signedIn.Headers.Add("Set-Cookie", "session=abc; path=/");
                return signedIn;
            }
            var response = new HttpResponseMessage(HttpStatusCode.OK);
            var signed = request.Headers.TryGetValues("Cookie", out var cookies) && cookies.Any(c => c.Contains("session=abc", StringComparison.Ordinal));
            if (host != "shop.test" || signed) response.Headers.Add("X-App-Version", serves);
            return response;
        }
    }

    static ProductOptions Shop(string credential = "{password}")
    {
        return new ProductOptions
        {
            Name = "Shop", Labels = ["area:shop"], Default = true, Tenant = "https://shop.test",
            UserVariable = "QA_USER", PasswordVariable = "QA_PASSWORD_SHOP",
            Live = new LiveOptions
            {
                Tag = "shop/v", Header = "X-App-Version", Url = "https://shop.test/api/session",
                SignIn = new LiveSignInOptions { Url = "https://shop.test/api/sign-in", Body = $"{{\"identity\":\"{{user}}\",\"credential\":\"{credential}\"}}" },
            },
        };
    }

    static readonly ProductOptions Clinic = new()
    {
        Name = "Clinic", Labels = ["area:clinic"], Tenant = "https://clinic.test",
        Live = new LiveOptions { Tag = "clinic/v", Header = "X-App-Version", Url = "https://clinic.test/" },
    };

    // main: `first` (shop/v1.0.0, clinic/v1.0.0), story 1's merge (shop/v1.1.0, clinic/v1.1.0), story 2's
    // merge (shop/v1.2.0). A release branch off shop/v1.0.0 carries story 2's merge as a pick, cut shop/v1.0.1.
    async Task<LiveBuilds> Live(ProductOptions? shop = null, bool clinic = false, Action<HarnessOptions>? configure = null)
    {
        Directory.CreateDirectory(_root);
        await Shell.Git(_root, "init", "-q", "--bare", "-b", "main", Remote);
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(_root, "clone", "-q", Remote, seed);
        await Shell.Git(seed, "checkout", "-q", "-b", "main");
        await Commit(seed, "first", "first");
        await Shell.Git(seed, "tag", "shop/v1.0.0");
        await Shell.Git(seed, "tag", "clinic/v1.0.0");
        _first = await Commit(seed, "one", "nsail#1 (#5)");
        await Shell.Git(seed, "tag", "shop/v1.1.0");
        await Shell.Git(seed, "tag", "clinic/v1.1.0");
        _second = await Commit(seed, "two", "nsail#2 (#6)");
        await Shell.Git(seed, "tag", "shop/v1.2.0");
        await Shell.Git(seed, "checkout", "-q", "-b", "release/shop/1", "shop/v1.0.0");
        await Shell.Git(seed, "-c", "user.name=r", "-c", "user.email=r@example.com", "cherry-pick", "-x", _second);
        await Shell.Git(seed, "tag", "shop/v1.0.1");
        await Shell.Git(seed, "push", "-q", "origin", "main", "release/shop/1", "--tags");

        var options = new HarnessOptions
        {
            WorkRoot = Path.Combine(_root, "work"),
            Repositories = [new RepositoryOptions { Name = "acme/app" }],
            Variables = { ["QA_USER"] = "ana", ["QA_PASSWORD_SHOP"] = "p\"w" },
            Seats = { ["qa"] = new AgentOptions { Signature = "— QA", Model = "m", Prompt = "walk" } },
            Workers = { ["test"] = new WorkerOptions { Type = "Test", Seat = "qa" } },
            Products = { ["shop"] = shop ?? Shop() },
        };
        if (clinic) options.Products["clinic"] = Clinic;
        configure?.Invoke(options);
        _repo = new DevJobRunTests.FileRepository(Remote) { Landed = new Merge(_first, DateTimeOffset.UtcNow.AddHours(-3)) };
        _repo.Merges[2] = new Merge(_second, DateTimeOffset.UtcNow.AddHours(-2));
        var workspace = new Workspace(Path.Combine(_root, "ws"), Remote, null, 1, "QA", "qa@example.com");
        var ctx = new JobContext(_board, new RepositorySet([(_repo, options.Repositories[0])]), new Dictionary<string, Workspace> { [_repo.Name] = workspace },
            new NoAgent(), options, [], new DevJobRunTests.Lines(), new BuildLeases(1));
        _history = new JobHistory(Path.Combine(_root, "history"));
        var live = new LiveBuilds(ctx, _history, _tenants);
        _loop = new HarnessLoop(null!, _board, null!, workspace, _history, null!, ctx, null!, null!, Options.Create(options), null!, new HarnessMetrics(), new WatchState(null),
            new HarnessState(Path.Combine(_root, "state")), NullLogger<HarnessLoop>.Instance) { Tenants = live };
        return live;
    }

    HarnessLoop _loop = null!;

    // Story 4 merged and in no version, only in `shop/v1.3.0-rc.1`; it wears the milestone of release #9, whose
    // issue names its ring at r9.shop.test. Story 2 shipped in shop/v1.2.0 and wears none.
    async Task Ring(RingMode? mode = RingMode.Own, string by = "harness", string at = "https://r9.shop.test", params string[] labels)
    {
        var shop = Shop();
        shop.Ring = mode is { } m ? new RingOptions { Mode = m, Domain = "shop.test" } : null;
        await Live(shop, configure: o =>
        {
            o.Board.ReleaseLabel = "release";
            o.MarkerAuthors.Add("fleet-mate");
            o.Workers["release-shop"] = new WorkerOptions { Type = "Release", Product = "Shop", Workflow = "release-shop.yml", Paths = "shop.paths" };
        });
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "checkout", "-q", "main");
        _repo.Merges[4] = new Merge(await Commit(seed, "four", "nsail#4 (#8)"), DateTimeOffset.UtcNow);
        await Shell.Git(seed, "tag", "shop/v1.3.0-rc.1");
        await Shell.Git(seed, "push", "-q", "origin", "main", "--tags");
        var version = _board.Plan("shop/v1.3.0").Number;
        _board.Add(9, "Shop 1.3", stage: Stages.InProgress, labels: ["release", "area:shop"]).Milestone = version;
        _board.Cards[9].Comments.Add(new StoryComment(DateTimeOffset.UtcNow.AddMinutes(-9), $"Its ring.\n{Markers.ReleaseRing("https://old.shop.test", "shop/v1.3.0-rc.0")}", by));
        _board.Cards[9].Comments.Add(new StoryComment(DateTimeOffset.UtcNow.AddMinutes(-5), $"Built.\n{Markers.ReleaseBuilt("shop/v1.3.0-rc.1", "abcdef1")}", "harness"));
        _board.Cards[9].Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Its ring.\n{Markers.ReleaseRing(at, "shop/v1.3.0-rc.1")}", by));
        _board.Add(4, stage: Stages.Released, labels: ["area:shop", .. labels]).Milestone = version;
        _board.Add(2, stage: Stages.Released, labels: ["area:shop"]);
    }

    // The pass over the walks of every story in Released, off the board as it stands.
    async Task<Plan> Planned()
    {
        var issues = await _board.Stories();
        var walks = issues.Where(i => i.Stage == Stages.Released).Select(i => new WorkItem(WorkKind.Qa, i.Number, null, "rest", "released", Worker: "test"));
        return await _loop.Live(new Plan([.. walks], [], []), new Fixture().Build() with { Issues = issues }, CancellationToken.None);
    }

    // The release's stories wait for its ring, and every other for the test tenant, each on its own build.
    [Fact]
    public async Task AStoryOfAReleaseWithARingIsReadAtTheRingItsIssueNamesLast()
    {
        await Ring();
        _tenants.Serve["shop.test"] = "1.2.0";
        _tenants.Serve["r9.shop.test"] = "1.2.0";

        var waits = await Planned();

        Assert.Equal([2], waits.Items.Select(i => i.Story!.Value));
        Assert.Equal("Shop: 1 story waits, `r9.shop.test` runs `shop/v1.2.0`, they need `shop/v1.3.0-rc.1`", Assert.Single(waits.Notes));
        Assert.Equal(["GET r9.shop.test/api/session", "GET shop.test/api/session", "POST r9.shop.test/api/sign-in", "POST shop.test/api/sign-in"], _tenants.Asked.Order(StringComparer.Ordinal));

        _tenants.Serve["r9.shop.test"] = "1.3.0-rc.1";
        var walked = await Planned();

        Assert.Equal([2, 4], walked.Items.Select(i => i.Story!.Value).Order());
        Assert.Empty(walked.Notes);
    }

    // A story a clone cannot prove, a product whose releases have no ring, a ring this harness did not name itself — another
    // login of the fleet's is no word on where a password goes — and one at an address its product does not allow are walked
    // on the test tenant, which takes no pre-release: the story waits there for a version.
    [Theory]
    [InlineData(null, "harness", null)]
    [InlineData(RingMode.None, "harness", null)]
    [InlineData(RingMode.Own, "a-person", null)]
    [InlineData(RingMode.Own, "fleet-mate", null)]
    [InlineData(RingMode.Own, "harness", Labels.WalkOnTest)]
    [InlineData(RingMode.Own, "harness", null, "http://r9.shop.test")]
    [InlineData(RingMode.Own, "harness", null, "https://r9.shop.test.evil.example")]
    [InlineData(RingMode.Own, "harness", null, "https://r9.shop.test@evil.example")]
    [InlineData(RingMode.Own, "harness", null, "https://r9-shop.test")]
    public async Task AStoryWithNoRingToBeWalkedOnIsReadAtTheTestTenant(RingMode? mode, string by, string? label, string at = "https://r9.shop.test")
    {
        await Ring(mode, by, at, label is null ? [] : [label]);
        _tenants.Serve["shop.test"] = "1.2.0";
        _tenants.Serve["r9.shop.test"] = "1.3.0-rc.1";

        var plan = await Planned();

        Assert.Equal([2], plan.Items.Select(i => i.Story!.Value));
        Assert.Equal("Shop: 1 story waits, `shop.test` runs `shop/v1.2.0`, no release holds them yet", Assert.Single(plan.Notes));
        Assert.All(_tenants.Asked, a => Assert.Contains(" shop.test/", a, StringComparison.Ordinal));

        // The test tenant given the release's build, as its last step does.
        _tenants.Serve["shop.test"] = "1.3.0-rc.1";
        Assert.Equal([2, 4], (await Planned()).Items.Select(i => i.Story!.Value).Order());
    }

    // A piece every product shares wears no product's label, or several: it is walked where the version that places it was
    // published, and not held by the default product, or by another it names, that has not taken it yet.
    [Theory]
    [InlineData("clinic/v1.1.0", true, true)]
    [InlineData("clinic/v1.1.0", false, true)]
    [InlineData("clinic/v1.1.0", false, true, "area:shop", "area:clinic")]
    [InlineData("1.0", true, false)]
    [InlineData(null, true, false)]
    [InlineData("clinic/v1.1.0", true, false, "area:shop")]
    public async Task AStoryOfNoOneProductIsWalkedOnTheProductOfItsVersion(string? milestone, bool open, bool walked, params string[] labels)
    {
        await Live(clinic: true, configure: o =>
        {
            o.Board.ReleaseLabel = "release";
            o.Workers["release-clinic"] = new WorkerOptions { Type = "Release", Product = "Clinic", Workflow = "release-clinic.yml", Paths = "clinic.paths" };
        });
        _board.Add(1, stage: Stages.Released, labels: ["area:kit", .. labels]).Milestone = milestone is null ? null : _board.Plan(milestone, open).Number;
        _tenants.Serve["shop.test"] = "1.0.0";
        _tenants.Serve["clinic.test"] = "1.1.0";

        var plan = await Planned();

        Assert.Equal(walked ? [1] : [], plan.Items.Select(i => i.Story!.Value));
        Assert.Equal(walked ? [] : ["Shop: 1 story waits, `shop.test` runs `shop/v1.0.0`, they need `shop/v1.1.0`"], plan.Notes);
    }

    [Fact]
    public void ARingIsReadFromAWholeLineThatNamesAnAddressAndABuild()
    {
        Assert.Equal(("https://r9.shop.test", "shop/v1.3.0-rc.1"), Markers.ReleaseRingOf($"Its ring.\n{Markers.ReleaseRing("https://r9.shop.test", "shop/v1.3.0-rc.1")}\n"));
        Assert.All(["<!-- harness:ring https://r9.shop.test -->", "<!-- harness:ring https://[r9 shop/v1.3.0-rc.1 -->", "<!-- harness:ring file:///etc shop/v1.3.0-rc.1 -->", "as in <!-- harness:ring https://r9.shop.test shop/v1.3.0-rc.1 -->"],
            body => Assert.Null(Markers.ReleaseRingOf(body)));
    }

    [Fact]
    public void AProductsRingIsItsTenantWithEveryAddressMovedAndTheSameSignIn()
    {
        var shop = Shop();
        var ring = shop.At("https://r9.shop.test/");

        Assert.Equal(("https://r9.shop.test", "https://r9.shop.test/api/session", "https://r9.shop.test/api/sign-in"), (ring.Tenant, ring.Live.Url, ring.Live.SignIn!.Url));
        Assert.Equal((shop.Live.SignIn!.Body, shop.UserVariable, shop.PasswordVariable, shop.Live.Header, shop.Live.Tag), (ring.Live.SignIn.Body, ring.UserVariable, ring.PasswordVariable, ring.Live.Header, ring.Live.Tag));
        Assert.Equal("https://shop.test/api/session", shop.Live.Url);
        Assert.Null(new ProductOptions { Tenant = "https://site.test" }.At("https://r9.site.test").Live.Url);
    }

    static async Task<string> Commit(string dir, string file, string message)
    {
        await File.WriteAllTextAsync(Path.Combine(dir, file + ".txt"), file);
        await Shell.Git(dir, "add", ".");
        await Shell.Git(dir, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message);
        return (await Shell.Run("git", ["rev-parse", "HEAD"], dir)).Output.Trim();
    }

    Issue Story(int n, params string[] labels)
    {
        if (!_board.Cards.ContainsKey(n)) _board.Add(n, stage: Stages.Released, labels: labels);
        return new Issue(n, "t", labels.ToHashSet(), Stages.Released, 0, [], -1, true, 0, 0);
    }

    static Task<LiveBuilds.Read> Pass(LiveBuilds live, IReadOnlyList<Issue> stories, IReadOnlyList<Release>? releases = null, DateTimeOffset? now = null)
    {
        return live.Of([.. stories.Select(s => (s, "test"))], releases ?? [], null, now ?? DateTimeOffset.UtcNow, CancellationToken.None);
    }

    // AC1, AC2, AC3: three stories, one sign-in and one read; the tenant behind holds them all and the line says it.
    [Fact]
    public async Task APassReadsTheTenantOnceForAllItsStoriesAndHoldsTheOnesItsBuildLacks()
    {
        var live = await Live();
        _tenants.Serve["shop.test"] = "1.0.0";
        var stories = new[] { Story(1, "area:shop"), Story(3, "area:shop"), Story(2, "area:shop") };
        _repo.Merges[3] = new Merge(_first, DateTimeOffset.UtcNow);

        var read = await Pass(live, stories);

        Assert.Equal(["POST shop.test/api/sign-in", "GET shop.test/api/session"], _tenants.Asked);
        Assert.Equal([1, 2, 3], read.Held.Order());
        Assert.Equal("Shop: 3 stories wait, `shop.test` runs `shop/v1.0.0`, they need `shop/v1.1.0`", Assert.Single(read.Notes));
        var awaited = Assert.Single(read.Awaited);
        Assert.Equal(("Shop", "shop/v1.0.0", "shop/v1.1.0", 3), (awaited.Product, awaited.Runs, awaited.Needs, awaited.Stories));
    }

    // A work root that refuses the mirror's config holds the walks and says so: the pass goes on.
    [Fact]
    public async Task AMirrorThatCannotBeWrittenHoldsTheWalksAndSaysWhy()
    {
        var live = await Live();
        var story = Story(1, "area:shop");
        _tenants.Serve["shop.test"] = "1.1.0";
        Assert.Empty((await Pass(live, [story])).Held);
        var config = Directory.EnumerateFiles(Path.Combine(_root, "ws"), "config", SearchOption.AllDirectories).Single(f => File.ReadAllText(f).Contains("[credential]", StringComparison.Ordinal));
        Directory.CreateDirectory(config + ".harness");

        var read = await Pass(live, [story]);

        Assert.Equal([1], read.Held);
        Assert.Empty(read.Said);
        Assert.StartsWith("1 walk(s) wait: the mirror's tags could not be read (", Assert.Single(read.Notes), StringComparison.Ordinal);
    }

    // AC6: the tenant takes the build between two passes; the second plans the walk, with no clock.
    [Fact]
    public async Task ATenantThatTakesTheBuildHasItsWalkPlannedOnTheNextPass()
    {
        var live = await Live();
        var story = Story(1, "area:shop");
        _tenants.Serve["shop.test"] = "1.0.0";
        Assert.Contains(1, (await Pass(live, [story])).Held);

        _tenants.Serve["shop.test"] = "1.1.0";
        var read = await Pass(live, [story]);

        Assert.Empty(read.Held);
        Assert.Empty(read.Notes);
        Assert.Empty(read.Awaited);
    }

    // AC1, AC3, K5: a story of two products waits for both and counts in each line it lacks; a story of one
    // product is not held by the other's tenant.
    [Fact]
    public async Task AStoryOfTwoProductsWaitsUntilBothRunIt()
    {
        var live = await Live(clinic: true);
        _tenants.Serve["shop.test"] = "1.1.0";
        _tenants.Serve["clinic.test"] = "1.0.0";

        var read = await Pass(live, [Story(1, "area:shop", "area:clinic"), Story(4, "area:shop")]);

        Assert.Equal([1], read.Held);
        Assert.Equal("Clinic: 1 story waits, `clinic.test` runs `clinic/v1.0.0`, they need `clinic/v1.1.0`", Assert.Single(read.Notes));

        _tenants.Serve["shop.test"] = "1.0.0";
        read = await Pass(live, [Story(1, "area:shop", "area:clinic")]);
        Assert.Equal(["Shop", "Clinic"], read.Awaited.Select(a => a.Product));
    }

    // AC5, K4: a tenant that does not answer, or whose sign-in fails, holds its own product's walks with the
    // reason, and the other product's walks are planned; no note carries the sign-in's values.
    [Fact]
    public async Task ATenantThatSaysNoBuildHoldsItsWalksAloneAndSaysWhy()
    {
        var live = await Live(clinic: true);
        _tenants.Serve["shop.test"] = "1.1.0";

        var read = await Pass(live, [Story(1, "area:clinic"), Story(4, "area:shop")]);

        Assert.Equal([1], read.Held);
        Assert.StartsWith("Clinic: 1 story waits, `clinic.test` says no build (it did not answer (Connection refused))", Assert.Single(read.Notes));
    }

    [Fact]
    public async Task AFailedSignInHoldsTheWalkAndItsNoteNamesNeitherTheUserNorThePassword()
    {
        var live = await Live(Shop(credential: "wrong"));
        _tenants.Serve["shop.test"] = "1.1.0";

        var read = await Pass(live, [Story(1, "area:shop")]);

        Assert.Equal([1], read.Held);
        var note = Assert.Single(read.Notes);
        Assert.Contains("says no build (its sign-in answered 401)", note);
        Assert.DoesNotContain("ana", note);
        Assert.DoesNotContain("p\"w", note);
        Assert.DoesNotContain("wrong", note);
    }

    // AC8: a merge that waits for its pin is in no release: the line counts it and says so.
    [Fact]
    public async Task AStoryNoReleaseHoldsIsCountedAndSaidSo()
    {
        var live = await Live();
        _tenants.Serve["shop.test"] = "1.0.0";
        _repo.Merges[5] = null;

        var read = await Pass(live, [Story(5, "area:shop")]);
        Assert.Equal("Shop: 1 story waits, `shop.test` runs `shop/v1.0.0`, no release holds them yet", Assert.Single(read.Notes));

        read = await Pass(live, [Story(5, "area:shop"), Story(1, "area:shop")]);
        Assert.Equal("Shop: 2 stories wait, `shop.test` runs `shop/v1.0.0`, they need `shop/v1.1.0` (1 in no release yet)", Assert.Single(read.Notes));
    }

    // AC4: past a day the line says since when, from the oldest release a waiting story needs, whatever
    // newer cut came after it; under a day it says nothing of it. Story 2 first ships in shop/v1.0.1, story 1 in shop/v1.1.0.
    [Fact]
    public async Task ATenantLatePastADaySaysSinceTheOldestReleaseItLacks()
    {
        var live = await Live();
        _tenants.Serve["shop.test"] = "1.0.0";
        var stories = new[] { Story(1, "area:shop"), Story(2, "area:shop") };
        var at = new DateTimeOffset(2026, 12, 24, 21, 10, 0, TimeSpan.Zero);
        Release[] releases = [new("shop/v1.2.0", at.AddHours(20)), new("shop/v1.1.0", at.AddHours(14)), new("shop/v1.0.1", at)];

        var young = await Pass(live, stories, releases, at.AddHours(20));
        var late = await Pass(live, stories, releases, at.AddHours(40));

        Assert.DoesNotContain("since", Assert.Single(young.Notes));
        Assert.Equal("Shop: 2 stories wait, `shop.test` runs `shop/v1.0.0`, they need `shop/v1.1.0` — not taken since 2026-12-24 21:10 UTC", Assert.Single(late.Notes));
        Assert.Equal(at, Assert.Single(late.Awaited).Since);
    }

    // AC7, K1: a walker that found the story not live on these builds is not sent again until one changes.
    [Fact]
    public async Task AWalkersNotLiveHoldsTheStoryInThePlanUntilABuildChanges()
    {
        var live = await Live();
        _tenants.Serve["shop.test"] = "1.1.0";
        var started = DateTimeOffset.UtcNow.AddHours(-1);
        _history.Record(new JobRecord("qa-1", "qa #1", 1, started, started.AddMinutes(20), "walked: NotLive at shop/v1.1.0", "log", "ok", true));

        var read = await Pass(live, [Story(1, "area:shop")]);
        Assert.Equal([1], read.Held);
        Assert.Contains("#1: a walker found it not live on these builds (shop/v1.1.0)", Assert.Single(read.Notes));

        _tenants.Serve["shop.test"] = "1.2.0";
        Assert.Empty((await Pass(live, [Story(1, "area:shop")])).Held);
    }

    // A tenant late for a day is read every pass, and git's history only when a product's tags changed.
    [Fact]
    public async Task APassAsksGitsHistoryAgainOnlyOnceATagIsCut()
    {
        var live = await Live();
        _tenants.Serve["shop.test"] = "1.0.0";
        var stories = new[] { Story(1, "area:shop"), Story(2, "area:shop") };
        var first = await Pass(live, stories);
        Assert.Equal(4, live.HistoryReads);

        var second = await Pass(live, stories);
        Assert.Equal(4, live.HistoryReads);
        Assert.Equal(first.Notes, second.Notes);

        // A release branch's cut carries story 1 as a pick: a lower version than the one that held it first.
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "-c", "user.name=r", "-c", "user.email=r@example.com", "cherry-pick", "-x", _first);
        await Shell.Git(seed, "tag", "shop/v1.0.2");
        await Shell.Git(seed, "push", "-q", "origin", "release/shop/1", "--tags");
        var third = await Pass(live, stories);

        Assert.Equal(8, live.HistoryReads);
        Assert.Equal("Shop: 2 stories wait, `shop.test` runs `shop/v1.0.0`, they need `shop/v1.0.2`", Assert.Single(third.Notes));
    }

    // Story 4 was fixed on the line 1.1 (shop/v1.1.1) and carried to main by a squash that names no pick (shop/v1.3.0).
    [Theory]
    [InlineData("1.1.1", false)]
    [InlineData("1.3.0", false)]
    [InlineData("1.2.0", true)]
    public async Task AStoryFixedOnALineWaitsForNoBuildThatHoldsItsMergeThereOrItsCarry(string serves, bool waits)
    {
        var live = await Live();
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "checkout", "-q", "-b", "release/shop/1.1", "shop/v1.1.0");
        var onLine = await Commit(seed, "four", "nsail#4 (#8)");
        await Shell.Git(seed, "tag", "shop/v1.1.1");
        await Shell.Git(seed, "checkout", "-q", "main");
        var carry = await Commit(seed, "four", "nsail#4 (#9)");
        await Shell.Git(seed, "tag", "shop/v1.3.0");
        await Shell.Git(seed, "push", "-q", "origin", "main", "release/shop/1.1", "--tags");
        _repo.Merges[4] = new Merge(carry, DateTimeOffset.UtcNow);
        _repo.Merged.Add(new PrRef(8, "nsail#4: four", "story/nsail-4", DateTimeOffset.UtcNow.AddHours(-1), "acme/app", onLine, "release/shop/1.1"));
        _tenants.Serve["shop.test"] = serves;

        var read = await Pass(live, [Story(4, "area:shop")]);

        Assert.Equal(waits, read.Held.Contains(4));
    }

    // Story 4, fixed on the line 1.1 and published as shop/v1.1.1, was worked again and merged there again: the build
    // that holds only its earlier merge does not hold its work.
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task AStoryWorkedAgainOnItsLineWaitsForTheBuildThatHoldsItsNewestMergeThere(bool again, bool waits)
    {
        var live = await Live();
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "checkout", "-q", "-b", "release/shop/1.1", "shop/v1.1.0");
        var onLine = await Commit(seed, "four", "nsail#4 (#8)");
        await Shell.Git(seed, "tag", "shop/v1.1.1");
        _repo.Merged.Add(new PrRef(8, "nsail#4: four", "story/nsail-4", DateTimeOffset.UtcNow.AddHours(-2), "acme/app", onLine, "release/shop/1.1"));
        if (again) _repo.Merged.Add(new PrRef(10, "nsail#4: four", "story/nsail-4", DateTimeOffset.UtcNow.AddHours(-1), "acme/app", await Commit(seed, "again", "nsail#4, again (#10)"), "release/shop/1.1"));
        await Shell.Git(seed, "checkout", "-q", "main");
        _repo.Merges[4] = new Merge(await Commit(seed, "four", "nsail#4 (#9)"), DateTimeOffset.UtcNow);
        await Shell.Git(seed, "push", "-q", "origin", "main", "release/shop/1.1", "--tags");
        _tenants.Serve["shop.test"] = "1.1.1";

        var read = await Pass(live, [Story(4, "area:shop")]);

        Assert.Equal(waits, read.Held.Contains(4));
    }

    // Two Test workers, each with its own product's sign-in: a tenant is asked with the one that walks it.
    [Fact]
    public async Task ATenantIsAskedWithTheSignInOfTheWorkerThatWalksIt()
    {
        var live = await Live(clinic: true, configure: o =>
        {
            o.Variables.Clear();
            o.Workers["test"].Variables["QA_USER"] = "nobody";
            o.Workers["shops"] = new WorkerOptions { Type = "Test", Seat = "qa", Variables = { ["QA_USER"] = "ana", ["QA_PASSWORD_SHOP"] = "p\"w" } };
        });
        _tenants.Serve["shop.test"] = "1.1.0";
        _tenants.Serve["clinic.test"] = "1.1.0";

        var read = await live.Of([(Story(1, "area:clinic"), "test"), (Story(4, "area:shop"), "shops")], [], null, DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.Empty(read.Held);
    }

    // Said: a build a tenant answered holds the story; a tenant's silence holds it too, and says nothing of it.
    [Fact]
    public async Task ATenantsSilenceHoldsAStoryWithoutSayingItsBuildLacksIt()
    {
        var live = await Live();
        Assert.Equal((1, 0), Counts(await Pass(live, [Story(1, "area:shop")])));

        _tenants.Serve["shop.test"] = "1.0.0";
        Assert.Equal((1, 1), Counts(await Pass(live, [Story(1, "area:shop")])));

        static (int Held, int Said) Counts(LiveBuilds.Read read)
        {
            return (read.Held.Count, read.Said.Count);
        }
    }

    // K5: the first release that holds a story counts a release branch's cut carrying it as a pick.
    [Fact]
    public async Task TheFirstReleaseHoldingAStoryCountsACherryPickOfItsMerge()
    {
        await Live();
        var dir = Path.Combine(_root, "seed");

        Assert.Equal("shop/v1.0.1", await LiveBuilds.FirstHolding(dir, _second, "shop/v"));
        Assert.Equal("shop/v1.1.0", await LiveBuilds.FirstHolding(dir, _first, "shop/v"));
        Assert.Null(await LiveBuilds.FirstHolding(dir, _second, "clinic/v"));
    }

    // A pre-release's tag is no build a test tenant takes: the story still waits for a version.
    [Fact]
    public async Task APreReleaseThatHoldsAStoryIsNotTheReleaseItWaitsFor()
    {
        var live = await Live();
        _tenants.Serve["shop.test"] = "1.0.0";
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "checkout", "-q", "main");
        _repo.Merges[4] = new Merge(await Commit(seed, "four", "nsail#4 (#8)"), DateTimeOffset.UtcNow);
        await Shell.Git(seed, "tag", "shop/v1.3.0-rc.1");
        await Shell.Git(seed, "push", "-q", "origin", "main", "--tags");

        Assert.Equal("Shop: 1 story waits, `shop.test` runs `shop/v1.0.0`, no release holds them yet", Assert.Single((await Pass(live, [Story(4, "area:shop")])).Notes));

        await Shell.Git(seed, "tag", "shop/v1.3.0");
        await Shell.Git(seed, "push", "-q", "origin", "--tags");
        Assert.Equal("Shop: 1 story waits, `shop.test` runs `shop/v1.0.0`, they need `shop/v1.3.0`", Assert.Single((await Pass(live, [Story(4, "area:shop")])).Notes));
    }

    [Fact]
    public async Task ATagOnlyProductIsReadAtItsNewestVersionAndNeverAtAPreRelease()
    {
        await Live();
        var seed = Path.Combine(_root, "seed");
        await Shell.Git(seed, "tag", "shop/v1.3.0-rc.1");
        var shop = new ProductOptions { Name = "Shop", Live = new LiveOptions { Tag = "shop/v", TagOnly = true } };

        Assert.Equal("shop/v1.2.0", (await LiveBuilds.Tag(seed, new WalkTarget(shop, null), new Dictionary<string, string>(), null, CancellationToken.None)).Tag);
        // On a release's ring, the build the ring was given.
        var ring = new WalkTarget(shop, new ReleaseRing(9, "https://r9.shop.test", "shop/v1.3.0-rc.1"));
        Assert.Equal("shop/v1.3.0-rc.1", (await LiveBuilds.Tag(seed, ring, new Dictionary<string, string>(), null, CancellationToken.None)).Tag);
    }

    // AC2: a walk that waits for a build leaves the plan, so no job starts, no lock is taken and nothing is
    // said; the story's other work stays. K3: a `no-walk` story, and a walk a worker's own command makes, are
    // not read for: they move as they do.
    [Fact]
    public void AHeldWalkLeavesThePlanAndANoWalkOrScriptedOneIsNotRead()
    {
        var options = new HarnessOptions
        {
            Workers =
            {
                ["test"] = new WorkerOptions { Type = "Test", Seat = "qa" },
                ["script"] = new WorkerOptions { Type = "Test", Command = "walk.sh" },
            },
        };
        WorkItem Walk(int n, string worker)
        {
            return new(WorkKind.Qa, n, null, "rest", "released", Worker: worker);
        }

        var plan = new Plan([Walk(1, "test"), Walk(2, "test"), Walk(3, "script"), Walk(1, "script"), new WorkItem(WorkKind.Analyze, 1, null, "rest", "rest")], [], ["a note"]);
        Issue[] issues =
        [
            new(1, "t", new HashSet<string>(), Stages.Released, 0, [], -1, true, 0, 0),
            new(2, "t", new HashSet<string> { Labels.NoWalk }, Stages.Released, 0, [], -1, true, 0, 0),
            new(3, "t", new HashSet<string>(), Stages.Released, 0, [], -1, true, 0, 0),
        ];

        var walks = HarnessLoop.Walks(plan, issues, options);
        Assert.Equal([(1, "test")], walks.Select(w => (w.Story.Number, w.Worker)));

        var awaited = new AwaitedBuild("Shop", "shop.test", "shop/v1.0.0", null, "shop/v1.1.0", null, 1, 0);
        var held = HarnessLoop.Held(plan, walks, new LiveBuilds.Read(new HashSet<int> { 1 }, new HashSet<int> { 1 }, ["Shop: 1 story waits"], [awaited]));

        Assert.Equal([(WorkKind.Qa, 2), (WorkKind.Qa, 3), (WorkKind.Qa, 1), (WorkKind.Analyze, 1)], held.Items.Select(i => (i.Kind, i.Story!.Value)));
        Assert.Equal(["a note", "Shop: 1 story waits"], held.Notes);
        Assert.Same(awaited, Assert.Single(held.AwaitedBuilds));
    }
}
