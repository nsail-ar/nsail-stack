// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A pin's PR main moved under keeps what was merged into its branch: main is merged into it over a real
// clone and pushed, and only a conflict that is not the pin's line goes to a story or closes it.
public partial class PinBumpTests
{
    const string Branch = $"stack/v{Version}";
    const string Fix = "test/NSail.Sales.Tests/Fix.cs";

    // The pin's file: the pin's line, and lines far enough from it to merge by themselves.
    static string Props(string version, string tail = "")
    {
        return $"<Project>\n  <PropertyGroup>\n    <NSailStackVersion>{version}</NSailStackVersion>\n  </PropertyGroup>\n  <ItemGroup>\n    <A />\n    <B />\n    <C />\n  </ItemGroup>\n{tail}</Project>\n";
    }

    // A commit of one file on a branch of the origin, which stays on main.
    static async Task<string> Put(string origin, string branch, string file, string text, string message)
    {
        await Shell.Git(origin, "checkout", "-q", branch);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(origin, file))!);
        await File.WriteAllTextAsync(Path.Combine(origin, file), text);
        await Shell.Git(origin, "add", ".");
        await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", message);
        var sha = await Shell.Git(origin, "rev-parse", "HEAD");
        await Shell.Git(origin, "checkout", "-q", "main");
        return sha;
    }

    // An origin whose main pins 0.1.1650, and the pin's branch off it with its pin commit.
    static async Task<string> Pinned()
    {
        var origin = Directory.CreateTempSubdirectory("pin-origin").FullName;
        foreach (var project in Projects.Append("NSail.Sales.Tests"))
        {
            Directory.CreateDirectory(Path.Combine(origin, "test", project));
            await File.WriteAllTextAsync(Path.Combine(origin, "test", project, project + ".csproj"), "<Project />");
        }
        await Shell.Git(origin, "init", "-q", "-b", "main");
        await File.WriteAllTextAsync(Path.Combine(origin, PinOf.File), Props("0.1.1650"));
        await Shell.Git(origin, "add", ".");
        await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", "base");
        await Shell.Git(origin, "branch", Branch);
        await Put(origin, Branch, PinOf.File, Props(Version), $"stack: v{Version}");
        return origin;
    }

    // The gate's job over the origin as it stands: the PR at its branch's head, as the code host reads it.
    static async Task<Bench> Meeting(string origin, string mainPin, bool conflicting, int commits)
    {
        var repo = new BumpRepo(mainPin, conflicting, remote: origin) { Head = await Shell.Git(origin, "rev-parse", Branch), Commits = commits };
        return new Bench { Repo = repo, Main = await Shell.Git(origin, "rev-parse", "main"), Builder = new SaidBuilder(Green(), AllRan, OnMain()) };
    }

    static async Task<bool> Holds(string origin, string ancestor, string commit)
    {
        return (await Shell.Run("git", ["merge-base", "--is-ancestor", ancestor, commit], origin)).ExitCode == 0;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task APinWhoseLineMainMovedTakesMainIntoItsBranchAndStaysOpen(bool work)
    {
        var origin = await Pinned();
        if (work) await Put(origin, Branch, Fix, "fixed", "a story's fix");
        var main = await Put(origin, "main", PinOf.File, Props("0.1.1652", "  <Target />\n"), "a product moves the pin");
        using var bench = await Meeting(origin, "0.1.1652", conflicting: true, commits: work ? 2 : 1);
        var before = bench.Sha;

        var outcome = await bench.Run();

        var head = await Shell.Git(origin, "rev-parse", Branch);
        Assert.NotEqual(before, head);
        Assert.True(await Holds(origin, before, head));
        Assert.True(await Holds(origin, main, head));
        Assert.Equal(Props(Version, "  <Target />\n").Trim(), await Shell.Git(origin, "show", $"{Branch}:{PinOf.File}"));
        Assert.Equal(work, (await Shell.Run("git", ["cat-file", "-e", $"{Branch}:{Fix}"], origin)).ExitCode == 0);
        Assert.Empty(bench.Repo.Closed);
        Assert.Empty(bench.Repo.Merges);
        Assert.Empty(bench.Board.Cards);
        Assert.Equal(0, bench.Builder.Gates);
        var said = Assert.Single(bench.Bodies);
        Assert.Contains($"the pin at `{Version}`", said);
        Assert.Contains(head[..8], said);
        Assert.Contains("brought into", outcome.Summary);
        Assert.False(outcome.Idle || outcome.Failed);
    }

    [Fact]
    public async Task APinWhoseConflictTheCodeHostHasNotReadYetMeetsMainAtItsGate()
    {
        var origin = await Pinned();
        await Put(origin, Branch, Fix, "fixed", "a story's fix");
        var main = await Put(origin, "main", PinOf.File, Props("0.1.1652"), "a product moves the pin");
        using var bench = await Meeting(origin, "0.1.1652", conflicting: false, commits: 2);

        var outcome = await bench.Run();

        Assert.True(await Holds(origin, main, await Shell.Git(origin, "rev-parse", Branch)));
        Assert.Equal(Props(Version).Trim(), await Shell.Git(origin, "show", $"{Branch}:{PinOf.File}"));
        Assert.Empty(bench.Repo.Closed);
        Assert.DoesNotContain(bench.Bodies, b => b.Contains("harness:gate:", StringComparison.Ordinal));
        Assert.Equal(0, bench.Builder.Gates);
        Assert.Contains("brought into", outcome.Summary);
    }

    // The branch a release cuts at an older pin's head (PinOffers.Open): that pin's commit, its merged
    // work, and the new pin's commit on top.
    [Fact]
    public async Task APinCutAtAnOlderPinsHeadMeetsMainAtItsFirstGate()
    {
        var origin = await Pinned();
        await Shell.Git(origin, "branch", "-m", Branch, "stack/v0.1.1653");
        await Put(origin, "stack/v0.1.1653", PinOf.File, Props("0.1.1653"), "stack: v0.1.1653");
        await Put(origin, "stack/v0.1.1653", Fix, "fixed", "a story's fix");
        await Shell.Git(origin, "branch", Branch, "stack/v0.1.1653");
        await Put(origin, Branch, PinOf.File, Props(Version), $"stack: v{Version}");
        await Put(origin, "main", PinOf.File, Props("0.1.1652"), "a product moves the pin");
        using var bench = await Meeting(origin, "0.1.1652", conflicting: true, commits: 4);

        await bench.Run();

        Assert.Empty(bench.Repo.Closed);
        Assert.Equal(Props(Version).Trim(), await Shell.Git(origin, "show", $"{Branch}:{PinOf.File}"));
        Assert.Equal("fixed", await Shell.Git(origin, "show", $"{Branch}:{Fix}"));
        Assert.True(await Holds(origin, await Shell.Git(origin, "rev-parse", "main"), await Shell.Git(origin, "rev-parse", Branch)));
    }

    // A red a story is settling, at the head main was merged over: the new head bears no hold and no
    // verdict, so the plan gates it whole, and a release still leaves the pin to its story.
    [Fact]
    public async Task AHeldPinThatMeetsMainIsGatedWholeAtItsNewHeadAndStillStands()
    {
        var origin = await Pinned();
        await Put(origin, "main", PinOf.File, Props("0.1.1652"), "a product moves the pin");
        using var bench = await Meeting(origin, "0.1.1652", conflicting: true, commits: 1);
        var since = DateTimeOffset.UtcNow.AddHours(-3);
        bench.Repo.Said.Add((Pr, $"**Gate (harness), red**\n{Markers.Gate(false, bench.Sha, Main)}"));
        bench.Repo.Said.Add((Pr, $"held\n{Markers.PinHeld(bench.Sha, 90, since)}"));

        await bench.Run();

        var head = await Shell.Git(origin, "rev-parse", Branch);
        bench.Repo.Head = head;
        bench.Repo.Conflicts = false;
        var options = FleetOptions();
        try
        {
            var listed = new OpenPr(Pr, $"stack: v{Version}", Branch, head, CiState.Green, "acme/app", head, HeadRepo: "acme/app");
            bench.Repo.Listed = listed;
            var repos = new RepositorySet([(bench.Repo, options.Repositories[0]), (new BumpRepo(Version, name: "acme/stack"), options.Repositories[1])]);
            var bumps = new List<PinBump>();
            await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadPrs(bench.Repo, Main, CancellationToken.None, bumps);
            var bump = Assert.Single(bumps);
            Assert.Null(bump.Gate);
            Assert.Null(bump.Held);
            Assert.Equal(since.ToUnixTimeSeconds(), bump.HeldSince?.ToUnixTimeSeconds());
            var plan = SampleWorkers.Plan(new Fixture().Bump(Pr, Version, bump.Gate, bump.Conflict, held: bump.Held, heldSince: bump.HeldSince).Build(), HarnessLoop.PlannerOptionsOf(options));
            Assert.True(Assert.Single(plan.Items, i => i.Pr == Pr).Suites);
            Assert.Contains("held on its red tests", await PinOffers.Stands(Context(bench.Repo, new MemoryBoard()), listed, CancellationToken.None));
        }
        finally
        {
            Directory.Delete(options.WorkRoot, recursive: true);
        }
    }

    [Fact]
    public async Task APinMainCaughtUpWithThatHoldsNoMergedWorkIsClosed()
    {
        var origin = await Pinned();
        await Put(origin, "main", PinOf.File, Props("0.1.1652"), "a product moves the pin");
        using (var first = await Meeting(origin, "0.1.1652", conflicting: true, commits: 1))
        {
            await first.Run();
            await Put(origin, "main", PinOf.File, Props("0.1.1656"), "a product moves the pin past it");
            var head = await Shell.Git(origin, "rev-parse", Branch);
            var later = new BumpRepo("0.1.1656", conflicting: true, remote: origin) { Head = head, Commits = 2 };
            var bench = new Bench { Repo = later, Main = first.Main, Builder = first.Builder };

            var outcome = await bench.Run();

            Assert.Contains("0.1.1656", Assert.Single(later.Closed).Why);
            Assert.Equal(head, await Shell.Git(origin, "rev-parse", Branch));
            Assert.True(outcome.Idle);
        }
    }

    [Fact]
    public async Task APinMainCaughtUpWithLandsWhatWasMergedIntoItsBranchOnMainsOwnPin()
    {
        var origin = await Pinned();
        await Put(origin, Branch, Fix, "fixed", "a story's fix");
        var main = await Put(origin, "main", PinOf.File, Props("0.1.1656", "  <Target />\n"), "a product moves the pin past it");
        using var bench = await Meeting(origin, "0.1.1656", conflicting: true, commits: 2);
        var before = bench.Sha;

        var met = await bench.Run();

        var head = await Shell.Git(origin, "rev-parse", Branch);
        Assert.True(await Holds(origin, before, head));
        Assert.True(await Holds(origin, main, head));
        Assert.Equal(Props("0.1.1656", "  <Target />\n").Trim(), await Shell.Git(origin, "show", $"{Branch}:{PinOf.File}"));
        Assert.Equal("fixed", await Shell.Git(origin, "show", $"{Branch}:{Fix}"));
        Assert.Empty(bench.Repo.Closed);
        Assert.Contains("pins `0.1.1656` already", Assert.Single(bench.Bodies));
        Assert.Contains("brought into", met.Summary);

        // The next pass: it merges, so its gate runs whole and it lands, with nothing pushed again.
        bench.Repo.Head = head;
        bench.Repo.Conflicts = false;
        bench.Repo.Commits = 3;
        var landed = await bench.Run();

        Assert.Equal((Pr, head), Assert.Single(bench.Repo.Merges));
        Assert.Empty(bench.Repo.Closed);
        Assert.Equal(1, bench.Builder.Gates);
        Assert.Equal(head, await Shell.Git(origin, "rev-parse", Branch));
        Assert.Contains("landed", landed.Summary);
    }

    [Fact]
    public async Task APinAtMainsOwnVersionThatHoldsMergedWorkIsGatedAndLandedAsItIs()
    {
        var origin = await Pinned();
        await Put(origin, Branch, Fix, "fixed", "a story's fix");
        await Put(origin, "main", PinOf.File, Props(Version), "a product moves the pin to it");
        using var bench = await Meeting(origin, Version, conflicting: false, commits: 2);

        var outcome = await bench.Run();

        Assert.Equal((Pr, bench.Sha), Assert.Single(bench.Repo.Merges));
        Assert.Empty(bench.Repo.Closed);
        Assert.Equal(bench.Sha, await Shell.Git(origin, "rev-parse", Branch));
        Assert.Contains("landed", outcome.Summary);
    }

    [Fact]
    public async Task APinThatNoLongerMergesIsClosed()
    {
        var origin = await Pinned();
        await Put(origin, Branch, "packages.lock", "the pin's", "stack: its lock");
        await Shell.Git(origin, "checkout", "-q", Branch);
        await Shell.Git(origin, "reset", "-q", "--soft", "HEAD~2");
        await Shell.Git(origin, "-c", "user.name=t", "-c", "user.email=t@example.com", "commit", "-q", "-m", $"stack: v{Version}");
        await Shell.Git(origin, "checkout", "-q", "main");
        await Put(origin, "main", "packages.lock", "main's", "main locks");
        using var bench = await Meeting(origin, "0.1.1650", conflicting: true, commits: 1);

        var outcome = await bench.Run();

        Assert.Contains("does not merge", Assert.Single(bench.Repo.Closed).Why);
        Assert.Equal(bench.Sha, await Shell.Git(origin, "rev-parse", Branch));
        Assert.Empty(bench.Board.Cards);
        Assert.True(outcome.Idle);
    }

    [Fact]
    public async Task APinTheCodeHostReadsInConflictThatMergesIsLeftForTheNextPass()
    {
        var origin = await Pinned();
        await Put(origin, "main", "moved.txt", "main", "main moves");
        using var bench = await Meeting(origin, "0.1.1650", conflicting: true, commits: 1);

        var outcome = await bench.Run();

        Assert.Empty(bench.Repo.Closed);
        Assert.Empty(bench.Bodies);
        Assert.Equal(bench.Sha, await Shell.Git(origin, "rev-parse", Branch));
        Assert.Equal(0, bench.Builder.Gates);
        Assert.True(outcome.Idle);
    }

    // Merged work main changed too, and merged work in the pin's own file beside a pin line main moved.
    [Theory]
    [InlineData(Fix, "fixed", "main's", "0.1.1650")]
    [InlineData(Fix, "fixed", "main's", "0.1.1656")]
    [InlineData("Directory.Build.props", null, null, "0.1.1652")]
    public async Task AConflictThatIsNotThePinsLineGoesOnceToTheStoryBuiltOnTheBranchAndThePinStaysOpen(string file, string? fix, string? mains, string mainPin)
    {
        var origin = await Pinned();
        await Put(origin, Branch, file, fix ?? Props(Version, "  <Fixed />\n"), "a story's fix");
        await Put(origin, "main", file, mains ?? Props(mainPin), "main changes it");
        if (mains is not null && mainPin != "0.1.1650") await Put(origin, "main", PinOf.File, Props(mainPin), "a product moves the pin");
        using var bench = await Meeting(origin, mainPin, conflicting: true, commits: 2);
        bench.Board.Add(90, TestsRedTitle, stage: "In-Progress");

        var outcome = await bench.Run();
        var again = await bench.Run();

        Assert.Empty(bench.Repo.Closed);
        Assert.Empty(bench.Repo.Merges);
        Assert.Equal(bench.Sha, await Shell.Git(origin, "rev-parse", Branch));
        Assert.Single(bench.Board.Cards);
        var told = Assert.Single(bench.Board.Cards[90].Comments).Body;
        Assert.Contains(file, told);
        Assert.Contains($"`{Branch}`", told);
        Assert.Contains("#90", Assert.Single(bench.Bodies));
        Assert.Equal(90, Markers.PinClashAt(bench.Bodies, bench.Sha));
        Assert.Null(Markers.PinClashAt(bench.Bodies, Sha));
        Assert.True(outcome.Failed);
        Assert.True(again.Idle);
        Assert.Equal(0, bench.Builder.Gates);
    }

    [Fact]
    public async Task AConflictWithNoStoryOpenFilesTheOneBuiltOnThePinsBranch()
    {
        var origin = await Pinned();
        await Put(origin, Branch, Fix, "fixed", "a story's fix");
        await Put(origin, "main", Fix, "main's", "main changes it");
        using var bench = await Meeting(origin, "0.1.1650", conflicting: true, commits: 2);

        await bench.Run();

        var (n, card) = Assert.Single(bench.Board.Cards);
        Assert.Equal(TestsRedTitle, card.Title);
        Assert.Contains("p1", card.Labels);
        Assert.Equal("Ready", card.Stage);
        Assert.Contains("merging `main` into this story's branch", card.Body);
        Assert.Equal(n, Markers.PinClashAt(bench.Bodies, bench.Sha));
    }

    [Fact]
    public async Task AConflictGoneToAStoryIsReadOffThePrAndPlannedNoMoreUntilTheHeadMoves()
    {
        var repo = new BumpRepo("0.1.1650") { Listed = new OpenPr(Pr, $"stack: v{Version}", Branch, Sha, CiState.Conflict, "acme/app", "a conflict told", HeadRepo: "acme/app") };
        repo.Said.Add((Pr, $"told\n{Markers.PinClash("0d0d0d0d0d0d0d0d", 88)}\n"));
        repo.Said.Add((Pr, $"told\n{Markers.PinClash(Sha, 90)}"));
        var options = Options();
        var repos = new RepositorySet([(repo, options.Repositories[0]), (new BumpRepo(Version, name: "acme/stack"), options.Repositories[1])]);
        var bumps = new List<PinBump>();
        await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadPrs(repo, Main, CancellationToken.None, bumps);
        var read = Assert.Single(bumps);

        var waits = SampleWorkers.Plan(new Fixture().Bump(12, "0.1.12", conflict: true, clash: 90).Build(), new PlannerOptions(Gate: true));
        var moved = SampleWorkers.Plan(new Fixture().Bump(12, "0.1.12", conflict: true).Build(), new PlannerOptions(Gate: true));
        var merges = SampleWorkers.Plan(new Fixture().Bump(12, "0.1.12", clash: 90).Build(), new PlannerOptions(Gate: true));

        Assert.True(read.Conflict);
        Assert.Equal(90, read.Clash);
        Assert.DoesNotContain(waits.Items, i => i.Pr == 12);
        Assert.Contains(waits.Notes, n => n.Contains("pin PR #12 (to 0.1.12) waits open on its conflict with main: #90"));
        Assert.Contains(moved.Items, i => i.Pr == 12);
        Assert.Contains(merges.Items, i => i.Pr == 12);
    }

    const string BuildError = "src/A.cs(1,1): error CS0246: The type 'NsGone' could not be found";

    // The gate's red at the PR's head with no failed test: its build's.
    static void RedOnItsBuild(Bench bench)
    {
        var errors = new HashSet<string> { BuildError };
        bench.Repo.Said.Add((Pr, $"**Gate (harness), red**\n\n```\n{BuildError}\n```\n{Markers.Gate(false, bench.Sha, Main)}\n{Markers.GateFailed(bench.Sha, Main, errors)}"));
    }

    [Fact]
    public async Task ABuildsRedOnAPinThatHoldsMergedWorkWaitsOpenOnTheStoryBuiltOnItsBranch()
    {
        var origin = await Pinned();
        await Put(origin, Branch, Fix, "fixed", "a story's fix");
        using var bench = await Meeting(origin, "0.1.1650", conflicting: false, commits: 2);
        RedOnItsBuild(bench);
        bench.Board.Add(4787, "the lookup behaviour", stage: "Merged", labels: "area:stack");
        bench.Board.Add(50, "adapt the kits", stage: "Ready").OpenBlockers.Add(4787);

        var outcome = await bench.Run();
        var again = await bench.Run();

        Assert.Empty(bench.Repo.Closed);
        Assert.Empty(bench.Repo.Merges);
        Assert.Equal(0, bench.Builder.Gates);
        Assert.Equal(3, bench.Board.Cards.Count);
        var (n, card) = Assert.Single(bench.Board.Cards, c => c.Value.Title == TestsRedTitle);
        Assert.Contains("p1", card.Labels);
        Assert.Equal("Ready", card.Stage);
        var said = Assert.Single(card.Comments).Body;
        Assert.Contains(BuildError, said);
        Assert.Contains($"`{Branch}`", said);
        var told = Assert.Single(bench.Board.Cards[50].Comments).Body;
        Assert.Contains("This story owns the adaptation", told);
        Assert.Contains(BuildError, told);
        Assert.Contains($"PR #{Pr} stays open", told);
        Assert.Contains($"#{n}", told);
        Assert.Equal(n, Markers.PinHeldAt(bench.Bodies, bench.Sha));
        Assert.Equal(2, bench.Bodies.Count);
        Assert.True(outcome.Failed);
        Assert.True(again.Idle);
    }

    [Fact]
    public async Task ABuildsRedOverMergedWorkFilesNoStoryForTheAdaptationWhenNoneOwnsIt()
    {
        var origin = await Pinned();
        await Put(origin, Branch, Fix, "fixed", "a story's fix");
        using var bench = await Meeting(origin, "0.1.1650", conflicting: false, commits: 2);
        RedOnItsBuild(bench);
        bench.Board.Add(90, TestsRedTitle, stage: "In-Progress");

        await bench.Run();

        Assert.Empty(bench.Repo.Closed);
        Assert.Single(bench.Board.Cards);
        Assert.Contains(BuildError, Assert.Single(bench.Board.Cards[90].Comments).Body);
        Assert.Equal(90, Markers.PinHeldAt(bench.Bodies, bench.Sha));
    }

    // A second commit that is main's own merged in is no merged work: the red closes the pin to its owner.
    [Fact]
    public async Task ABuildsRedOnAPinThatMetMainAndHoldsNoMergedWorkIsStillClosedToTheOwner()
    {
        var origin = await Pinned();
        await Put(origin, "main", PinOf.File, Props("0.1.1652"), "a product moves the pin");
        using (var first = await Meeting(origin, "0.1.1652", conflicting: true, commits: 1))
        {
            await first.Run();
            var later = new BumpRepo("0.1.1652", remote: origin) { Head = await Shell.Git(origin, "rev-parse", Branch), Commits = 2 };
            var bench = new Bench { Repo = later, Main = first.Main, Builder = first.Builder };
            RedOnItsBuild(bench);

            await bench.Run();

            Assert.Single(later.Closed);
            Assert.StartsWith("fix: the default branch builds at ", Assert.Single(bench.Board.Cards).Value.Title);
            Assert.Null(Markers.PinHeldAt(bench.Bodies, bench.Sha));
        }
    }

    [Fact]
    public async Task APinsBranchThatMovedUnderTheJobIsNotOverwritten()
    {
        var origin = await Pinned();
        await Put(origin, "main", PinOf.File, Props("0.1.1652"), "a product moves the pin");
        using var bench = await Meeting(origin, "0.1.1652", conflicting: true, commits: 1);
        var merged = await Put(origin, Branch, Fix, "fixed", "a story's fix lands meanwhile");

        var outcome = await bench.Run();

        Assert.Equal(merged, await Shell.Git(origin, "rev-parse", Branch));
        Assert.Empty(bench.Repo.Closed);
        Assert.Empty(bench.Bodies);
        Assert.Contains("refused", outcome.Summary);
        Assert.True(outcome.Failed);
    }
}
