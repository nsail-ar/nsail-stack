// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A blocker merged in a pinned repository has landed for what waits on it once a release of that
// repository holds the merge, whether or not the default branch's pin does yet: the dependent moves it.
public class PinnedBlockerTests
{
    static readonly DateTimeOffset MergedAt = DateTimeOffset.Parse("2026-11-10T10:00:00Z");

    sealed class Calls
    {
        public int Merges;
    }

    static (RepositorySet Repos, HarnessOptions Options) Repos(bool released, Calls? calls = null, bool pinned = false, bool down = false, bool pinDown = false)
    {
        var lib = new RepositoryOptions { Name = "acme/lib", Label = "area:lib", Pin = new PinOptions { File = "pin.props", Pattern = "<V>([^<]+)</V>", Ref = "v{version}" } };
        var options = new HarnessOptions { Repositories = [new RepositoryOptions { Name = "acme/app" }, lib] };
        var app = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => "acme/app",
            ["MergeOf"] = _ => Task.FromResult<Merge?>(null),
            ["Changes"] = _ => pinDown ? Task.FromException<IReadOnlyList<Merge>>(new ProviderException("the read failed", 502))
                : Task.FromResult<IReadOnlyList<Merge>>(pinned ? [new Merge("bump", MergedAt.AddHours(1))] : []),
            ["FileAt"] = _ => Task.FromResult<string?>("<V>1.0.1</V>"),
        });
        var libRepo = Stub<IRepository>.Make(new Dictionary<string, Func<object?[], object?>>
        {
            ["get_Name"] = _ => "acme/lib",
            ["MergeOf"] = a =>
            {
                if (calls is not null) calls.Merges++;
                return Task.FromResult<Merge?>((int)a[0]! == 2 ? new Merge("fixsha", MergedAt) : null);
            },
            ["NewestTag"] = _ => down ? Task.FromException<string?>(new ProviderException("the read failed", 502)) : Task.FromResult<string?>(released ? "v1.0.1" : "v1.0.0"),
            ["Holds"] = a => Task.FromResult((string)a[0]! == "v1.0.1"),
        });
        return (new RepositorySet([(app, options.Repositories[0]), (libRepo, lib)]), options);
    }

    static async Task<HashSet<int>> Awaiting(bool released, Fixture board, Calls? calls = null)
    {
        var (repos, options) = Repos(released, calls);
        return await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadAwaitingRelease(board.Build().Issues);
    }

    [Fact]
    public async Task AMergedBlockerWaitsForARelease()
    {
        var board = new Fixture().Story(1, "Ready", blockers: [2]).Story(2, "Merged", "area:lib");

        Assert.Equal([2], await Awaiting(released: false, board));
        Assert.Empty(await Awaiting(released: true, board));
    }

    // The default branch cannot take the release until the dependent adapts it: waiting for the pin
    // would wait forever.
    [Fact]
    public async Task AReleasedBlockerLandsBeforeThePinHoldsIt()
    {
        var (repos, options) = Repos(released: true, pinned: false);
        var issues = new Fixture().Story(1, "Ready", blockers: [2]).Story(2, "Merged", "area:lib").Build().Issues;

        Assert.Empty(await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadAwaitingRelease(issues));
        Assert.Null(await repos.LandingOf(2));
    }

    // A release is cut from the default branch: a story merged in a pinned repository is in it once that branch's
    // pin holds the merge, whatever release of the repository holds it. Asked only while a release issue is open.
    [Theory]
    [InlineData(true, false, "2")]
    [InlineData(true, true, "")]
    [InlineData(false, false, "")]
    public async Task AMergedStoryOfAPinnedRepositoryAwaitsItsPinWhileAReleaseIssueIsOpen(bool release, bool pinned, string awaits)
    {
        var (repos, options) = Repos(released: true, pinned: pinned);
        options.Board.ReleaseLabel = "release";
        var board = new Fixture().Story(2, "Merged", "area:lib").Story(3, "Merged", "area:shop");
        if (release) board.Story(7, "Ready", "release,area:shop");

        var read = await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadAwaitingPin(board.Build().Issues);

        Assert.Equal(awaits, string.Join(",", read));
    }

    // The code host does not answer for a story's pin: the story awaits it on this pass, and the pass says so.
    [Fact]
    public async Task AMergedStoryWhosePinCouldNotBeReadAwaitsItAndThePassSaysSo()
    {
        var (repos, options) = Repos(released: true, pinDown: true);
        options.Board.ReleaseLabel = "release";
        var board = new Fixture().Story(2, "Merged", "area:lib").Story(7, "Ready", "release,area:shop");
        var unread = new List<string>();

        var read = await new SnapshotReader(new MemoryBoard(), repos, null!, options).ReadAwaitingPin(board.Build().Issues, CancellationToken.None, unread);

        Assert.Equal([2], read);
        Assert.Equal("#2: whether the default branch's pin holds its merge could not be read (the read failed): the releases that wait for it are held", Assert.Single(unread));
    }

    [Fact]
    public async Task OnlyAMergedBlockerOfAPinnedRepositoryIsAsked()
    {
        var calls = new Calls();
        var board = new Fixture()
            .Story(1, "Ready", blockers: [2, 3, 4])
            .Story(2, "Released", "area:lib")
            .Story(3, "Merged", "area:shop")
            .Story(4, "In-Progress", "area:lib")
            .Story(5, "Merged", "area:lib");

        Assert.Empty(await Awaiting(released: false, board, calls));
        Assert.Equal(0, calls.Merges);
    }

    [Fact]
    public async Task ABlockerAReleaseHoldsIsNotAskedAgainWhileItStaysMerged()
    {
        var calls = new Calls();
        var (repos, options) = Repos(released: true, calls);
        var reader = new SnapshotReader(new MemoryBoard(), repos, null!, options);
        var issues = new Fixture().Story(1, "Ready", blockers: [2]).Story(2, "Merged", "area:lib").Build().Issues;

        await reader.ReadAwaitingRelease(issues);
        await reader.ReadAwaitingRelease(issues);

        Assert.Equal(1, calls.Merges);
    }

    [Fact]
    public void TheDependentIsNotBuiltAndItsHoldStaysWhileTheBlockerWaitsForARelease()
    {
        var waiting = new Fixture().Story(1, "Ready", blockers: [2]).Story(2, "Merged").Story(3, "Ready", "blocked", blockers: [2]).AwaitingRelease(2);
        var landed = new Fixture().Story(1, "Ready", blockers: [2]).Story(2, "Merged").Story(3, "Ready", "blocked", blockers: [2]);

        var held = SampleWorkers.Plan(waiting.Build());
        var free = SampleWorkers.Plan(landed.Build());

        Assert.DoesNotContain(held.Items, i => i.Story == 1);
        Assert.DoesNotContain(held.Chores, c => c.Story == 3);
        Assert.Contains(free.Items, i => i.Story == 1);
        Assert.Contains(free.Chores, c => c is { Kind: ChoreKind.Unlock, Story: 3, Value: "blocked" });
    }

    [Fact]
    public async Task ABlockerNamedInWordsHoldsTheStoryWhileItWaitsForARelease()
    {
        var board = new MemoryBoard();
        board.Add(1, body: "blocked by #2");
        board.Add(2, stage: "Merged");

        var open = await WrittenBlockers.Link(board, 1, board.Cards[1].Body, "app", repos: Repos(released: false).Repos);

        Assert.Equal([2], open);
        Assert.Contains("blocked", board.Cards[1].Labels);
    }

    // A release the provider failed to read is not one that holds the merge: the job ends on the provider.
    [Fact]
    public async Task ABlockerWhoseReleaseTheProviderFailedToReadIsNotTakenForLanded()
    {
        var board = new MemoryBoard();
        board.Add(1, body: "blocked by #2");
        board.Add(2, stage: "Merged");

        await Assert.ThrowsAsync<ProviderException>(() => WrittenBlockers.Link(board, 1, board.Cards[1].Body, "app", repos: Repos(released: false, down: true).Repos));
    }

    [Fact]
    public async Task ABlockerNamedInWordsThatAReleaseHoldsHoldsNothing()
    {
        var board = new MemoryBoard();
        board.Add(1, body: "blocked by #2");
        board.Add(2, stage: "Merged");

        Assert.Empty(await WrittenBlockers.Link(board, 1, board.Cards[1].Body, "app", repos: Repos(released: true).Repos));
        Assert.DoesNotContain("blocked", board.Cards[1].Labels);
    }
}
