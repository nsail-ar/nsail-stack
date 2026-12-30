// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Repositories;
using static NSail.Harness.Tests.RedRig;

namespace NSail.Harness.Tests;

// The cut a release issue asks for: the version its milestone names, the issue as the release's log, the
// red that hangs from it, and its wait in QA once it published.
public partial class ReleaseIssueTests
{
    const string V13 = "shop/v1.3.0";

    static readonly (string, string?)[] Fixed = [($"tests/{Price}", "green, now 2\n")];

    static async Task<RedRig> Rig(IStoryLock? locks = null)
    {
        var rig = new RedRig { Locks = locks };
        rig.Options.Board.ReleaseLabel = "release";
        rig.Options.Products["shop"] = new ProductOptions { Name = "Shop", Labels = ["area:shop"] };
        rig.Options.Products["clinic"] = new ProductOptions { Name = "Clinic", Labels = ["area:clinic"] };
        await rig.Start();
        return rig;
    }

    static WorkItem Asked(int issue = 7)
    {
        return new WorkItem(WorkKind.Release, issue, null, "release", ReleaseJob.AskedBy(issue), "release-shop.yml", Worker: "release", ProductName: "Shop");
    }

    // A release issue: `milestone` titles the one it wears — none, a preview — and each story of `scope` wears it too.
    static MemoryBoard.Card Issue(RedRig rig, string? milestone = null, int n = 7, string stage = Stages.Ready, params int[] scope)
    {
        var card = rig.Board.Add(n, "Shop, the next one", stage: stage, labels: ["release", "area:shop"]);
        if (milestone is null) return card;
        card.Milestone = rig.Board.Titled(milestone).Number;
        foreach (var story in scope) rig.Board.Cards[story].Milestone = card.Milestone;
        return card;
    }

    // A story merged into main by its own PR.
    static async Task<string> Lands(RedRig rig, int story, string title = "a story")
    {
        await rig.Write($"shop/{story}.txt", "work\n");
        var sha = await rig.Land($"app#{story}: {title}", 60 + story, story);
        rig.Board.Add(story, title, stage: Stages.Merged, labels: ["area:shop"]);
        return sha;
    }

    static string Said(MemoryBoard.Card card)
    {
        return string.Join("\n====\n", card.Comments.Select(c => c.Body));
    }

    // The commit the issue last said it pressed its workflow at.
    static string Pressed(MemoryBoard.Card card)
    {
        return card.Comments.Select(c => Markers.ReleaseDispatchedOf(c.Body)).Last(p => p is not null)!.Value.Sha;
    }

    // The workflow the issue pressed brought its version out, and the job that follows finds it.
    static async Task<JobOutcome> Out(RedRig rig, string tag, int issue = 7)
    {
        await rig.Released(tag, Pressed(rig.Board.Cards[issue]));
        return await rig.Run(Asked(issue));
    }

    // The issue's last press is this old.
    static void Ages(MemoryBoard.Card card, TimeSpan age)
    {
        var at = card.Comments.FindLastIndex(c => Markers.ReleaseDispatchedOf(c.Body) is not null);
        card.Comments[at] = card.Comments[at] with { At = DateTimeOffset.UtcNow - age };
    }

    // Published, the issue is the version's walk: open where stories are walked until each of its own closes.
    [FactOn("linux")]
    public async Task TheVersionItsMilestoneNamesIsTheOneItsCutPublishesAndTheIssueWaitsOpenInQa()
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);

        await rig.Run(Asked());
        var outcome = await Out(rig, V13);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.3.0 }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Contains($"The release job cuts this release: `{V13}`, at `{head[..8]}`.", Said(issue));
        Assert.Contains($"Published `{V13}` at `{head[..8]}`.", Said(issue));
        Assert.Contains("**It carries:** #41.", Said(issue));
        Assert.Contains(Markers.ReleasePublished, Said(issue));
        Assert.Null(issue.ClosedAt);
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.Equal(issue.Milestone, rig.Board.Cards[41].Milestone);
        Assert.True(rig.Board.Plans[issue.Milestone!.Value].Open);
    }

    // A rig whose machine publishes Shop itself (the worker's Packages): packed here, pushed to its feed and tagged, with
    // no workflow pressed.
    static async Task<RedRig> Packing()
    {
        var rig = new RedRig();
        rig.Options.Board.ReleaseLabel = "release";
        rig.Options.Products["shop"] = new ProductOptions { Name = "Shop", Labels = ["area:shop"] };
        rig.Options.Repositories[0].Build = new BuildOptions { Solution = "Shop.sln" };
        await rig.Start(new RedRig.RigDotnet(rig));
        var token = Path.Combine(rig.Root, "token");
        await File.WriteAllTextAsync(token, "s3cret\n");
        rig.Options.Registry = new RegistryOptions { User = "acme-bot", TokenFile = token };
        rig.Options.Workers["release"].Packages = new PackagesOptions { Pack = "Shop.sln", Feed = "https://feed.example/index.json" };
        Executable.Write(Path.Combine(rig.Root, "bin", "dotnet"), "#!/bin/sh\n[ \"$1\" = pack ] || exit 0\nwhile [ $# -gt 0 ]; do if [ \"$1\" = --output ]; then out=$2; fi; shift; done\n: > \"$out/Shop.1.3.0.nupkg\"\n");
        await rig.Write("Shop.sln", "");
        return rig;
    }

    // The line's fixes are built on its branch and its patches cut from it: it is born where the line's first version
    // published, once its tag is there. One already there — a hand's, or the line's first story's — stands where it is,
    // and a release that opens no line leaves none.
    [TheoryOn("linux")]
    [InlineData("1.3", false, "published")]
    [InlineData("1.3", true, "first")]
    [InlineData(null, false, null)]
    public async Task TheLinesBranchIsBornAtTheCommitItsFirstVersionPublishedAt(string? version, bool there, string? at)
    {
        using var rig = await Packing();
        var first = (await rig.Head("main"))!;
        if (there) await rig.Push(first, "release/shop/1.3");
        var head = await Lands(rig, 41);
        var issue = Issue(rig, version is null ? null : $"shop/v{version}", scope: 41);
        var job = new ReleaseJob(Asked(), rig.Ctx, new JobHistory(Path.Combine(rig.Root, "history"))) { Feeds = new HttpClient(new Feed()) };

        var outcome = await job.Run(1, rig.Log, CancellationToken.None);
        await Lands(rig, 42);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.EndsWith("published", outcome.Summary, StringComparison.Ordinal);
        Assert.Equal(at switch { "published" => head, "first" => first, _ => null }, await rig.Head("release/shop/1.3"));
        var lines = (await Shell.Git(rig.Remote, "for-each-ref", "--format=%(refname:short)", "refs/heads/release")).Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(ReleaseJob.IsLineBranch);
        Assert.Equal(at is null ? [] : ["release/shop/1.3"], lines);
        Assert.Equal(at is not null, rig.Ctx.Repos.Lined);
        Assert.DoesNotContain("could not be opened", Said(issue));
    }

    // A workflow that was pressed has published nothing yet, and may never: no branch is left at a commit no version is at.
    [FactOn("linux")]
    public async Task AVersionWhoseWorkflowWasOnlyPressedLeavesNoLinesBranch()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        Issue(rig, "shop/v1.3", scope: 41);

        await rig.Run(Asked());

        Assert.Single(rig.Repo.Dispatched);
        Assert.Null(await rig.Head("release/shop/1.3"));
        Assert.False(rig.Ctx.Repos.Lined);
    }

    // The workflow the issue pressed makes the tag: once the version is out the line's branch is born at the tag's
    // commit, wherever the workflow put it, and stands there whatever the job does after.
    [FactOn("linux")]
    public async Task TheLinesBranchIsBornAtTheTagOfTheVersionItsWorkflowBroughtOut()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = Issue(rig, "shop/v1.3", scope: 41);
        await rig.Run(Asked());
        await rig.Write("shop/version.txt", "1.3.0\n");
        var tagged = await rig.Commit("chore(shop): the version, as the workflow writes it");
        await rig.Released(V13, tagged);

        var outcome = await rig.Run(Asked());
        await Lands(rig, 42);
        await rig.Run(Asked());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(tagged, await rig.Head("release/shop/1.3"));
        Assert.True(rig.Ctx.Repos.Lined);
        Assert.DoesNotContain("could not be opened", Said(issue));
    }

    // The job stopped between the published word and the branch: the issue still stands In-Progress, and the next job
    // opens the line at the tag its word names.
    [FactOn("linux")]
    public async Task ALinesBranchNotOpenedWhenTheJobStoppedAfterItsWordIsOpenedByTheNextJob()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = Issue(rig, "shop/v1.3", scope: 41);
        await rig.Run(Asked());
        var pressed = Pressed(issue);
        await rig.Released(V13, pressed);
        issue.Comments.Add(new(DateTimeOffset.UtcNow, $"Published.\n{Markers.ReleasePublished}\n{Markers.ReleaseCut(pressed)}\n{Markers.ReleaseTag(V13)}\n{Markers.ReleaseMilestone(issue.Milestone!.Value)}", rig.Board.Actor));

        var outcome = await rig.Run(Asked());

        Assert.Equal("release #7 published already: what follows its word is done", outcome.Summary);
        Assert.Equal(pressed, await rig.Head("release/shop/1.3"));
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // A preview's stories are the ones its cut carries: it waits open where they are walked, and says
    // the commit it published at, by which the walk of its tag finds it.
    [FactOn("linux")]
    public async Task AnIssueWithNoMilestoneIsAPreviewNumberedAsTheDaysCutIsAndWaitsForWhatItsCutCarries()
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig);

        await rig.Run(Asked());
        var outcome = await Out(rig, "shop/v1.0.1");

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head} }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Contains($"The release job cuts this release: a preview, at `{head[..8]}`.", Said(issue));
        Assert.Contains($"{Markers.ReleasePublished}\n{Markers.ReleaseCut(head)}", Said(issue));
        Assert.Null(issue.ClosedAt);
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // Its cut carries no story and nothing hangs from it: there is nothing to walk, and it closes as it publishes.
    [FactOn("linux")]
    public async Task APreviewWhoseCutCarriesNoStoryClosesAsItPublishes()
    {
        using var rig = await Rig();
        await rig.Write("shop/unasked.txt", "work\n");
        var head = await rig.Land("a change no story asked for", 61, 0);
        var issue = Issue(rig);

        await rig.Run(Asked());
        var pressed = (issue.Stage, issue.ClosedAt);
        var outcome = await Out(rig, "shop/v1.0.1");

        Assert.Equal((Stages.InProgress, null), pressed);
        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head} }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Contains(Markers.ReleasePublished, Said(issue));
        Assert.NotNull(issue.ClosedAt);
        Assert.Equal(Stages.Closed, issue.Stage);
    }

    // A preview with something hung from it waits open, as an epic does, until that closes.
    [FactOn("linux")]
    public async Task APreviewWithStoriesHungWaitsOpenInQaToo()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = Issue(rig);
        issue.Children.Add(41);

        await rig.Run(Asked());
        await Out(rig, "shop/v1.0.1");

        Assert.Single(rig.Repo.Dispatched);
        Assert.Null(issue.ClosedAt);
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // A workflow cuts it: the issue says the press and stays In-Progress, and says it published only once
    // the code host shows the version — once, whichever harness's job finds it.
    [FactOn("linux")]
    public async Task AWorkflowsPressIsSaidAndTheIssuePublishesOnceTheVersionIsOutAndOnlyOnce()
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);

        var pressed = await rig.Run(Asked());
        var said = Said(issue);
        var stood = issue.Stage;
        var waits = await rig.Run(Asked());
        var found = await Out(rig, V13);
        var other = await rig.Run(Asked());

        Assert.Equal($"suite green at {head[..8]} — release-shop.yml dispatched", pressed.Summary);
        Assert.Contains($"`release-shop.yml` is pressed at `{head[..8]}` for `{V13}`", said);
        Assert.Contains(Markers.ReleaseDispatched(head, "1.3.0", "shop/v1.0.0"), said);
        Assert.DoesNotContain(Markers.ReleasePublished, said);
        Assert.Equal(Stages.InProgress, stood);
        Assert.True(waits.Idle, waits.Summary);
        Assert.StartsWith($"release #7 waits for release-shop.yml, pressed at {head[..8]} ", waits.Summary);
        Assert.Equal($"release #7 published: release-shop.yml, pressed at {head[..8]}, brought {V13} out", found.Summary);
        Assert.True(other.Idle, other.Summary);
        Assert.Single(rig.Repo.Dispatched);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleasePublished, StringComparison.Ordinal));
        Assert.Contains($"{Markers.ReleasePublished}\n{Markers.ReleaseCut(head)}", Said(issue));
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.Contains(rig.Repo.Marks, m => m.Context == Markers.CutContext("shop") && m.Ok);
    }

    // The workflow numbers a preview's cut: its release is the first of the product since the press whose
    // tag holds the commit pressed at.
    [FactOn("linux")]
    public async Task APreviewsPressIsMatchedByTheReleaseWhoseTagHoldsItsCommit()
    {
        using var rig = await Rig();
        var first = await rig.Head("main");
        var head = await Lands(rig, 41);
        var issue = Issue(rig);
        await rig.Run(Asked());
        await rig.Released("shop/v1.0.1", first!);

        var another = await rig.Run(Asked());
        var own = await Out(rig, "shop/v1.0.2");

        Assert.Contains(Markers.ReleaseDispatched(head, null, "shop/v1.0.0"), Said(issue));
        Assert.True(another.Idle, another.Summary);
        Assert.Equal($"release #7 published: release-shop.yml, pressed at {head[..8]}, brought shop/v1.0.2 out", own.Summary);
        Assert.Contains($"Published `shop/v1.0.2` at `{head[..8]}`.", Said(issue));
        Assert.Contains("**It carries:** #41.", Said(issue));
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // The run failed, or never ran: past the worker's PublishMinutes the issue says so once and waits for a
    // hand, and with `hand` off the workflow is pressed again, its wait counted anew.
    [TheoryOn("linux")]
    [InlineData(null, 59, false)]
    [InlineData(null, 61, true)]
    [InlineData(5, 4, false)]
    [InlineData(5, 6, true)]
    public async Task APressThatBringsNoVersionOutIsSaidOnceItsWaitIsOverAndPressedAgainWithTheHandOff(int? minutes, int age, bool overdue)
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        rig.Options.Workers["release"].PublishMinutes = minutes;
        await rig.Run(Asked());
        Ages(issue, TimeSpan.FromMinutes(age));

        var outcome = await rig.Run(Asked());
        var again = await rig.Run(Asked());

        Assert.Single(rig.Repo.Dispatched);
        Assert.Equal(Stages.InProgress, issue.Stage);
        if (!overdue)
        {
            Assert.True(outcome.Idle, outcome.Summary);
            Assert.DoesNotContain(Labels.Hand, issue.Labels);
            Assert.DoesNotContain(Markers.ReleaseOverdue(head), Said(issue));
            return;
        }
        Assert.True(outcome.Failed);
        Assert.Equal($"release #7: release-shop.yml, pressed at {head[..8]}, brought no version out in {minutes ?? 60} min — a hand's", outcome.Summary);
        Assert.Equal("release #7 is no longer armed", again.Summary);
        Assert.Contains(Labels.Hand, issue.Labels);
        var said = Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseOverdue(head), StringComparison.Ordinal)).Body;
        Assert.Contains($"`release-shop.yml` was pressed at `{head[..8]}` for `{V13}` and no such version is out after {minutes ?? 60} min", said);

        await rig.Board.RemoveLabel(7, Labels.Hand);
        var pressed = await rig.Run(Asked());
        var waits = await rig.Run(Asked());

        Assert.False(pressed.Failed, pressed.Summary);
        Assert.Equal(2, rig.Repo.Dispatched.Count);
        Assert.True(waits.Idle, waits.Summary);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseOverdue(head), StringComparison.Ordinal));
    }

    // The version came out after all, with the issue held for that press: it publishes, and the hold goes.
    [FactOn("linux")]
    public async Task AVersionThatComesOutAfterItsPressWasSaidOverdueIsPublishedAllTheSame()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        await rig.Run(Asked());
        Ages(issue, TimeSpan.FromMinutes(61));
        await rig.Run(Asked());
        var held = issue.Labels.Contains(Labels.Hand);

        var outcome = await Out(rig, V13);

        Assert.True(held);
        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Single(rig.Repo.Dispatched);
        Assert.Contains(Markers.ReleasePublished, Said(issue));
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
    }

    // The word is said before the press: a job that dies between the two leaves an issue that says it
    // pressed, which no later job presses for again — it waits, and is said overdue like any other.
    [FactOn("linux")]
    public async Task AJobThatDiesBetweenItsWordAndThePressNeverPressesTwice()
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        rig.Repo.NextDispatchThrows = new IOException("the harness stopped");

        await Assert.ThrowsAsync<IOException>(() => rig.Run(Asked()));
        var restarted = await rig.Run(Asked());
        Ages(issue, TimeSpan.FromMinutes(61));
        var overdue = await rig.Run(Asked());

        Assert.Contains(Markers.ReleaseDispatched(head, "1.3.0", "shop/v1.0.0"), Said(issue));
        Assert.True(restarted.Idle, restarted.Summary);
        Assert.True(overdue.Failed);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Equal(Stages.InProgress, issue.Stage);

        await rig.Board.RemoveLabel(7, Labels.Hand);
        await rig.Run(Asked());

        Assert.Single(rig.Repo.Dispatched);
    }

    // A press the code host refuses is said at once, with what it answered.
    [FactOn("linux")]
    public async Task APressTheCodeHostRefusesIsSaidAtOnceAndHeldForAHand()
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        rig.Repo.NextDispatchThrows = new ProviderException("no workflow release-shop.yml", 404);

        await Assert.ThrowsAsync<ProviderException>(() => rig.Run(Asked()));
        var held = await rig.Run(Asked());

        Assert.Empty(rig.Repo.Dispatched);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Contains($"`release-shop.yml` was not pressed at `{head[..8]}`: no workflow release-shop.yml.", Said(issue));
        Assert.Equal("release #7 is no longer armed", held.Summary);

        await rig.Board.RemoveLabel(7, Labels.Hand);
        var pressed = await rig.Run(Asked());

        Assert.False(pressed.Failed, pressed.Summary);
        Assert.Single(rig.Repo.Dispatched);
    }

    // The job stopped right after the published word: the next turn does every step that follows it — the
    // story the cut does not hold leaves the milestone, the `hand` taken for the press goes, the issue
    // moves — and cuts nothing.
    [TheoryOn("linux")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnIssueThatPublishedAndStillStandsInProgressHasEveryStepAfterItsWordDoneAgain(bool overdue)
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        await rig.Run(Asked());
        if (overdue)
        {
            Ages(issue, TimeSpan.FromMinutes(61));
            await rig.Run(Asked());
        }
        await Lands(rig, 42);
        rig.Board.Cards[42].Milestone = issue.Milestone;
        await rig.Released(V13, Pressed(issue));
        rig.Board.NextSetMilestoneThrows = new IOException("the harness stopped");
        await Assert.ThrowsAsync<IOException>(() => rig.Run(Asked()));
        var stopped = (issue.Stage, issue.Labels.Contains(Labels.Hand), rig.Board.Cards[42].Milestone);

        var outcome = await rig.Run(Asked());
        var again = await rig.Run(Asked());

        Assert.Equal((Stages.InProgress, overdue, issue.Milestone), stopped);
        Assert.Equal("release #7 published already: what follows its word is done", outcome.Summary);
        Assert.False(outcome.Failed);
        Assert.Single(rig.Repo.Dispatched);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleasePublished, StringComparison.Ordinal));
        Assert.Contains("**Not in this version:** #42", Said(issue));
        Assert.Null(rig.Board.Cards[42].Milestone);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.Equal("release #7 is no longer armed", again.Summary);
    }

    // A release that blocks another holds it until it publishes, not until its stories are walked.
    [FactOn("linux")]
    public async Task AReleaseBlockedByOneThatPublishedIsCutThoughThatOneIsStillOpen()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        await Lands(rig, 42);
        Issue(rig, M13, scope: 41);
        var next = Issue(rig, M14, n: 8, scope: 42);
        next.OpenBlockers.Add(7);
        var held = await rig.Run(Asked(8));
        await rig.Run(Asked());
        var pressed = await rig.Run(Asked(8));
        await Out(rig, V13);
        // The commit #7 published carries its tag: the next version is cut on one that holds something new.
        await Lands(rig, 43);

        var outcome = await rig.Run(Asked(8));

        Assert.Equal("release #8 waits for #7", held.Summary);
        Assert.Equal("release #8 waits for #7", pressed.Summary);
        Assert.Null(rig.Board.Cards[7].ClosedAt);
        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(2, rig.Repo.Dispatched.Count);
        Assert.Equal(Stages.InProgress, next.Stage);
    }

    // The board refuses the close: the issue is not moved to Closed first, so it stays armed and the next job closes it.
    [FactOn("linux")]
    public async Task AReleaseTheBoardRefusedToCloseStaysArmedAndIsClosedByTheNextJob()
    {
        using var rig = await Rig();
        var issue = Issue(rig);
        rig.Board.NextCloseThrows = new ProviderException("the board refused the close", 502);

        var refused = await Record.ExceptionAsync(() => rig.Run(Asked()));
        var left = (issue.Stage, issue.ClosedAt);
        var outcome = await rig.Run(Asked());

        Assert.IsType<ProviderException>(refused);
        Assert.Equal((Stages.Ready, null), left);
        Assert.Equal("nothing new for shop since shop/v1.0.0 — release #7 closed with nothing published", outcome.Summary);
        Assert.NotNull(issue.ClosedAt);
        Assert.Equal(Stages.Closed, issue.Stage);
    }

    [FactOn("linux")]
    public async Task APreviewWithNothingNewIsClosedUnpublishedAndCanBeArmedAgain()
    {
        using var rig = await Rig();
        var issue = Issue(rig);

        var outcome = await rig.Run(Asked());

        Assert.Equal("nothing new for shop since shop/v1.0.0 — release #7 closed with nothing published", outcome.Summary);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Contains("Nothing reaches Shop since `shop/v1.0.0`: there is no preview to cut.", Assert.Single(issue.Comments).Body);
        Assert.NotNull(issue.ClosedAt);

        await rig.Board.Reopen(7);
        issue.Stage = Stages.Ready;
        var head = await Lands(rig, 41);
        await rig.Run(Asked());

        Assert.Contains(head, Assert.Single(rig.Repo.Dispatched).Inputs);
    }

    // A milestone whose other issues are all closed is a scope resolved, not an empty one. The commit is one no tag
    // of the product stands on.
    [FactOn("linux")]
    public async Task AVersionWhoseMilestonesIssuesAreAllClosedIsCutWithNothingNewUnderTheProductsPaths()
    {
        using var rig = await Rig();
        await rig.Write("docs/later.txt", "later");
        var head = await rig.Commit("docs: later");
        rig.Board.Add(41, "a story that shipped in a preview", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow, labels: ["area:shop"]);
        Issue(rig, M13, scope: 41);

        await rig.Run(Asked());

        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.3.0 }}"), Assert.Single(rig.Repo.Dispatched));
    }

    [TheoryOn("linux")]
    [InlineData("shop/v1.3-rc1", "its milestone `shop/v1.3-rc1` reads as no version of Shop (`shop/v1.3`, `shop/v1.3.0`)")]
    [InlineData("v1.3", "its milestone `v1.3` reads as no version of Shop (`shop/v1.3`, `shop/v1.3.0`)")]
    [InlineData("Sprint 12", "its milestone `Sprint 12` reads as no version of Shop (`shop/v1.3`, `shop/v1.3.0`)")]
    [InlineData("shop/v1.0.0", "`shop/v1.0.0` is tagged already")]
    [InlineData("shop/v0.9", "`shop/v0.9.0` is under Shop's newest version, `shop/v1.0.0`")]
    [InlineData("empty", "it names a version (1.3.0) and no issue wears its milestone nor blocks it")]
    [InlineData("reds", "it names a version (1.3.0) and no issue wears its milestone nor blocks it")]
    [InlineData("twice", "#6 asks for Shop 1.3.0 too, and is the older")]
    [InlineData("twin", "#6 is a release of the milestone `shop/v1.3` too, and a milestone has one release issue")]
    [InlineData("unlinked", "#43 is in its scope and stands merged with no merged PR and no commit named for it")]
    [InlineData("closed shop/v1.3", "its milestone `shop/v1.3` is closed, as the milestone of a version already cut is")]
    [InlineData("closed shop/v1.3.0", "its milestone `shop/v1.3.0` is closed, as the milestone of a version already cut is")]
    public async Task AVersionThatCannotBeCutIsSaidOnceAndWaitsForAHand(string milestone, string why)
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        if (milestone == "twice") Issue(rig, "shop/v1.3.0", n: 6, stage: Stages.Backlog);
        if (milestone == "twin") Issue(rig, M13, n: 6, stage: Stages.Backlog);
        if (milestone == "reds") rig.Board.Add(9, ShopRed, stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow);
        if (milestone == "unlinked") rig.Board.Add(43, "merged by a hand", stage: Stages.Merged, labels: ["area:shop"]);
        var closed = milestone.StartsWith("closed ", StringComparison.Ordinal);
        var issue = Issue(rig, milestone is "empty" or "reds" or "twice" or "twin" or "unlinked" ? M13 : closed ? milestone["closed ".Length..] : milestone, scope: milestone switch { "empty" => [], "reds" => [9], "unlinked" => [41, 43], _ => [41] });
        if (milestone == "reds") issue.Children.Add(9);
        if (closed) await rig.Board.CloseMilestone(issue.Milestone!.Value);

        var outcome = await rig.Run(Asked());
        await rig.Board.RemoveLabel(7, Labels.Hand);
        var again = await rig.Run(Asked());

        Assert.True(outcome.Failed);
        Assert.Equal(outcome.Summary, again.Summary);
        Assert.Contains(why, outcome.Summary);
        Assert.Contains(why, Assert.Single(issue.Comments).Body);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Equal(Stages.Ready, issue.Stage);
        Assert.Null(issue.ClosedAt);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Empty(rig.Suites);
    }

    // A milestone closed while its release's cut runs is the stamp of that cut: nothing is refused for it.
    [FactOn("linux")]
    public async Task AMilestoneClosedWhileItsReleaseIsCutRefusesNothing()
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, stage: Stages.InProgress, scope: 41);
        await rig.Board.CloseMilestone(issue.Milestone!.Value);

        await rig.Run(Asked());

        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.3.0 }}"), Assert.Single(rig.Repo.Dispatched));
    }

    [FactOn("linux")]
    public async Task AnExplicitBlockerMakesAVersionWithNoStoryOfItsOwnARelease()
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13);
        issue.Blockers.Add(41);

        await rig.Run(Asked());

        Assert.Contains(head, Assert.Single(rig.Repo.Dispatched).Inputs);
    }

    // A fix is cut from its line's branch: what the default branch carries of a later version is not in it, and
    // refuses nothing.
    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFixReleaseIsCutFromItsLineWhileMainCarriesAStoryOfALaterVersion(bool later)
    {
        using var rig = await Rig();
        await rig.Push((await rig.Head("main"))!, Line);
        if (later) await Lands(rig, 45);
        var tip = await FixedOnTheLine(rig, 41);
        Issue(rig, "shop/v1.1", n: 8, stage: Stages.Backlog, scope: later ? [45] : []);
        var issue = Issue(rig, "shop/v1.0.1", scope: 41);

        var outcome = await rig.Run(Asked());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {tip}, version = 1.0.1 }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        Assert.DoesNotContain("#45", Said(issue));
    }

    // The plan the job came from may be older than a story given the release's milestone since.
    [FactOn("linux")]
    public async Task AStoryThatHasNotLandedHoldsTheJobToo()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        rig.Board.Add(42, "not built yet", stage: Stages.Ready);
        var issue = Issue(rig, M13, scope: [41, 42]);

        var outcome = await rig.Run(Asked());

        Assert.Equal("release #7 waits for #42", outcome.Summary);
        Assert.True(outcome.Idle);
        Assert.Empty(issue.Comments);
        Assert.Equal(Stages.Ready, issue.Stage);
    }

    [FactOn("linux")]
    public async Task ItSaysWhatMainCarriesBeyondItsScopeWhenItsCutStarts()
    {
        using var rig = await Rig();
        await Lands(rig, 41, "the price in the version");
        await Lands(rig, 42, "a price `nobody` asked for");
        await Lands(rig, 43, "a blocker's work");
        var issue = Issue(rig, M13, scope: 41);
        issue.Blockers.Add(43);

        await rig.Run(Asked());

        var started = issue.Comments[0].Body;
        Assert.Contains("**The default branch carries beyond this release's scope**, merged since `shop/v1.0.0`: #42.", started);
        Assert.Contains(Untrusted.Line, started);
        Assert.Contains("app#42 — a price `nobody` asked for", started);
        Assert.DoesNotContain("app#41 —", started);
        Assert.DoesNotContain("app#43 —", started);
    }

    // The issue stands In-Progress while its release runs, the red hangs from it, and the job that found
    // the red takes it to the release in the same turn.
    [FactOn("linux")]
    public async Task ARedHangsFromItAndTheIssueStaysOpenAndInProgressUntilItsReleasePublishes()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var broken = await rig.Break();
        var issue = Issue(rig, M13, scope: 41);
        var seen = new List<(string Stage, bool Open, IReadOnlyList<int> Children)>();
        rig.Seats.Analyst = Ready();
        rig.Seats.Reviewer = Reads("clean");
        rig.Seats.Builder = async (run, nth) =>
        {
            seen.Add((issue.Stage, issue.ClosedAt is null, [.. issue.Children]));
            await BuildsIt(Fixed)(run, nth);
        };

        var outcome = await rig.Run(Asked());

        Assert.False(outcome.Failed, outcome.Summary);
        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title == ShopRed).Key;
        Assert.Equal((Stages.InProgress, true), (seen[0].Stage, seen[0].Open));
        Assert.Equal([red], seen[0].Children);
        Assert.Contains($"Its suite went red at `{broken[..8]}`: the red is #{red}", Said(issue));
        var tip = await rig.Head(await rig.Branch());
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {tip}, version = 1.3.0 }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Null(issue.ClosedAt);
        Assert.Equal(Stages.InProgress, issue.Stage);
        Assert.Equal(tip, Pressed(issue));

        await Out(rig, V13);

        Assert.Null(issue.ClosedAt);
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // The red's job comes back while the workflow its release pressed has not brought the version out: it
    // waits for it, and presses nothing.
    [FactOn("linux")]
    public async Task ARedsJobPressesNothingWhileItsReleaseWaitsForItsPress()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        await rig.Break();
        var issue = Issue(rig, M13, scope: 41);
        rig.Seats.Analyst = Ready();
        rig.Seats.Reviewer = Reads("clean");
        rig.Seats.Builder = BuildsIt(Fixed);
        await rig.Run(Asked());
        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title == ShopRed).Key;
        var tip = Pressed(issue);

        var again = await rig.Run(rig.GoesOn(red));

        Assert.True(again.Idle, again.Summary);
        Assert.Equal($"release #7, whose red #{red} is, pressed release-shop.yml at {tip[..8]} and waits for its version: #{red} waits for it", again.Summary);
        Assert.Single(rig.Repo.Dispatched);
        Assert.Single(issue.Comments, c => Markers.ReleaseDispatchedOf(c.Body) is not null);
    }

    // The workflow a release pressed while its red stood open brought nothing out: the red's job, the only one
    // planned for the product, says so on the issue, which takes `hand`.
    [FactOn("linux")]
    public async Task ARedsJobSaysThePressOfItsReleaseThatBroughtNoVersionOut()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        await rig.Break();
        var issue = Issue(rig, M13, scope: 41);
        rig.Seats.Analyst = Ready();
        rig.Seats.Reviewer = Reads("clean");
        rig.Seats.Builder = BuildsIt(Fixed);
        await rig.Run(Asked());
        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title == ShopRed).Key;
        var tip = Pressed(issue);
        Ages(issue, TimeSpan.FromMinutes(61));

        var overdue = await rig.Run(rig.GoesOn(red));

        Assert.True(overdue.Failed, overdue.Summary);
        Assert.Equal($"release #7: release-shop.yml, pressed at {tip[..8]}, brought no version out in 60 min — a hand's", overdue.Summary);
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseOverdue(tip), StringComparison.Ordinal));
        Assert.Single(rig.Repo.Dispatched);
    }

    [FactOn("linux")]
    public async Task ARedLeftForAHandHoldsItsReleaseTheSameWayWhereItStands()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        await rig.Break();
        var issue = Issue(rig, M13, scope: 41);
        rig.Seats.Analyst = async (_, _) =>
        {
            var found = rig.Board.Cards.Single(c => c.Value.Title == ShopRed).Key;
            await rig.Board.AddLabels(found, Labels.Stalled);
            await rig.Board.Comment(found, $"A hand's.\n{Markers.HandHeld}");
        };

        await rig.Run(Asked());

        var red = rig.Board.Cards.Single(c => c.Value.Title == ShopRed).Key;
        Assert.Contains(Labels.Hand, issue.Labels);
        Assert.Equal(Stages.InProgress, issue.Stage);
        Assert.Null(issue.ClosedAt);
        Assert.Contains($"The red of this release, #{red}, waits under `hand`: so does this release", Said(issue));
        Assert.Empty(rig.Repo.Dispatched);
    }

    // The job dies between the red and its story — here the board refuses the story: the head keeps no red mark with
    // no story behind it, so the next job runs the suite there again and reports the red.
    [FactOn("linux")]
    public async Task ARedWhoseStoryWasNotFiledIsReportedByTheNextJob()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var broken = await rig.Break();
        var issue = Issue(rig, M13, scope: 41);
        rig.Seats.Analyst = async (_, _) =>
        {
            var found = rig.Board.Cards.Single(c => c.Value.Title == ShopRed).Key;
            await rig.Board.AddLabels(found, Labels.Stalled);
            await rig.Board.Comment(found, $"A hand's.\n{Markers.HandHeld}");
        };
        rig.Board.CreatesLeft = 0;

        var died = await Record.ExceptionAsync(() => rig.Run(Asked()));
        var marked = rig.Repo.Marks.Any(m => m.Sha == broken && m.Context == Markers.SuiteContext("shop"));
        rig.Board.CreatesLeft = null;
        await rig.Run(Asked());

        Assert.IsType<ProviderException>(died);
        Assert.False(marked);
        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title == ShopRed).Key;
        Assert.Contains($"Its suite went red at `{broken[..8]}`: the red is #{red}", Said(issue));
        Assert.Contains(rig.Repo.Marks, m => m.Sha == broken && m.Context == Markers.SuiteContext("shop") && !m.Ok);
    }

    // The job dies right after the red's story is filed — here the code host refuses the suite's mark: the issue
    // names its red already, so the job that takes the red on finds its release and publishes no automatic number.
    [FactOn("linux")]
    public async Task ARedWhoseJobDiedAtItsMarkIsNamedOnItsReleaseAlready()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var broken = await rig.Break();
        var issue = Issue(rig, M13, scope: 41);
        rig.Repo.Marking = context =>
        {
            if (context == Markers.SuiteContext("shop")) throw new ProviderException("the code host refused the mark", 502);
        };

        var died = await Record.ExceptionAsync(() => rig.Run(Asked()));

        Assert.IsType<ProviderException>(died);
        var red = Assert.Single(rig.Board.Cards, c => c.Value.Title == ShopRed).Key;
        Assert.Contains(Markers.ReleaseRed(red), Said(issue));
        Assert.Contains($"Its suite went red at `{broken[..8]}`: the red is #{red}", Said(issue));
    }

    // The job that takes a release's red on from another's finds the issue by what was said on it.
    [FactOn("linux")]
    public async Task TheJobThatTakesItsRedOnPublishesItsVersion()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var broken = await rig.Break();
        await rig.Push(broken, "release/shop/20261222");
        rig.Red(broken, TimeSpan.FromMinutes(20), Stages.Merged);
        var issue = Issue(rig, M13, stage: Stages.InProgress, scope: 41);
        issue.Children.Add(5);
        issue.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Its suite went red.\n{Markers.ReleaseRed(5)}", "harness"));
        await rig.Write($"tests/{Price}", "green, now 2\n");
        await rig.Land();
        var locked = new List<int>();
        rig.Ctx.Acquire = (_, story) =>
        {
            locked.Add(story);
            return Task.FromResult(true);
        };

        await rig.Run(rig.GoesOn(5));

        var tip = await rig.Head("release/shop/20261222");
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {tip}, version = 1.3.0 }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Equal([7], locked);
        Assert.Equal(tip, Pressed(issue));

        await Out(rig, V13);

        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // Two releases stand in their cut, each with a red: the job that takes one's mended red to its cut
    // holds the turn for its release by its own lock, on that red. A builder's lock on the other's red
    // holds it for the other and for no one else, as a move of that red within the lapse does: of two
    // that hold the turn the first in line cuts, so the job waits only where the other is before it. A
    // red nobody works on holds nothing, whoever is first.
    [TheoryOn("linux")]
    [InlineData(9, "mended", null)]
    [InlineData(9, "touched", null)]
    [InlineData(6, "mended", 6)]
    [InlineData(6, "touched", 6)]
    [InlineData(6, "left", null)]
    public async Task OfTwoReleasesWhoseRedsAreInWorkTheJobOfTheFirstInLineCuts(int other, string how, int? behind)
    {
        var now = DateTimeOffset.UtcNow;
        var locks = new PairLocks();
        using var rig = await Rig(locks);
        await Lands(rig, 41);
        var broken = await rig.Break();
        await rig.Push(broken, "release/shop/20261222");
        rig.Red(broken, TimeSpan.FromMinutes(20), Stages.Merged).TouchedAt = now.AddHours(-2);
        var issue = Issue(rig, M13, stage: Stages.InProgress, scope: 41);
        issue.Children.Add(5);
        issue.Comments.Add(new StoryComment(now, $"Its suite went red.\n{Markers.ReleaseRed(5)}", "harness"));
        rig.Board.Add(other, "Clinic 2.0", stage: Stages.InProgress, labels: ["release", "area:clinic"]).Children.Add(15);
        rig.Board.Add(15, ShopRed, stage: Stages.Analyze, labels: ["p1"]).TouchedAt = how == "touched" ? now.AddMinutes(-5) : now.AddHours(-72);
        if (how == "mended") locks.Stories[15] = new LockHolder("box2", "dev-15", "Dev", now.AddMinutes(-2));
        locks.Stories[5] = new LockHolder("box1", "release-5", "Release", now);
        await rig.Write($"tests/{Price}", "green, now 2\n");
        await rig.Land();

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.Equal(behind is null ? 1 : 0, rig.Repo.Dispatched.Count);
        if (behind is { } first) Assert.Contains($"release #7 waits its turn behind release #{first} (Clinic 2.0): one release cuts at a time: nothing is cut", outcome.Summary);
        Assert.Empty(await locks.Named());
    }

    // The release the red is of cannot be cut — it asks for something else than was read, for a version that is
    // out, it stands in Ready with a story its analysis did not read, or another release holds the turn,
    // moved on the board a moment ago — so the
    // job that takes its red on mends it
    // and cuts nothing: what main holds is not published under an automatic number in its place.
    [TheoryOn("linux")]
    [InlineData("turn", "release #7 waits its turn behind release #6 (Clinic 2.0): one release cuts at a time: nothing is cut")]
    [InlineData("joined", "release #7 is not cut: #42 joined its scope after its analysis — back to Analyze once its scope stands still")]
    [InlineData("changed", "release #7 asks for something else than its analysis read, and went back to Analyze: nothing is cut")]
    [InlineData("unfit", "release #7 cannot be cut as it asks, and waits for a hand: nothing is cut")]
    public async Task TheJobThatTakesOnTheRedOfAReleaseThatCannotBeCutPublishesNothing(string how, string why)
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var broken = await rig.Break();
        await rig.Push(broken, "release/shop/20261222");
        rig.Red(broken, TimeSpan.FromMinutes(20), Stages.Merged);
        var issue = Issue(rig, how switch { "changed" => M14, "joined" or "turn" => M13, _ => "shop/v1.0.0" }, stage: how == "joined" ? Stages.Ready : Stages.InProgress, scope: 41);
        if (how == "turn")
        {
            rig.Board.Add(6, "Clinic 2.0", stage: Stages.InProgress, labels: ["release", "area:clinic"]).TouchedAt = DateTimeOffset.UtcNow;
        }
        if (how == "joined")
        {
            rig.Board.Add(42, "added after the analysis", stage: Stages.Merged).Milestone = issue.Milestone;
            issue.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Ready.\n\n{Markers.ReleaseAnalyzed("1.3.0")}\n{Markers.ReleaseScope([41])}", "harness"));
        }
        issue.Children.Add(5);
        issue.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Its suite went red.\n{Markers.ReleaseRed(5)}", "harness"));
        if (how == "changed") issue.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Ready.\n\n{Markers.ReleaseAnalyzed("1.3.0")}", "harness"));
        await rig.Write($"tests/{Price}", "green, now 2\n");
        await rig.Land();

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.Empty(rig.Repo.Dispatched);
        Assert.Contains(why, outcome.Summary);
        Assert.Equal(how switch { "changed" => Stages.Analyze, "joined" => Stages.Ready, _ => Stages.InProgress }, issue.Stage);
        Assert.Equal(how == "unfit", issue.Labels.Contains(Labels.Hand));
        Assert.DoesNotContain(Markers.ReleasePublished, Said(issue));
    }

    // From its press on a release goes by what the press recorded: its milestone renamed or taken off the
    // issue, the version asked of the workflow publishes all the same, the word names the milestone, and
    // the story that took that milestone after the cut began leaves it.
    [TheoryOn("linux")]
    [InlineData("renamed")]
    [InlineData("removed")]
    public async Task AMilestoneRenamedOrTakenOffAfterThePressChangesNothingOfTheRelease(string how)
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        var worn = issue.Milestone!.Value;
        await rig.Run(Asked());
        await Lands(rig, 42);
        rig.Board.Cards[42].Milestone = worn;
        if (how == "renamed") rig.Board.Plans[worn] = rig.Board.Plans[worn] with { Title = "Sprint 12" };
        else issue.Milestone = null;

        var outcome = await Out(rig, V13);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Single(rig.Repo.Dispatched);
        var word = Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleasePublished, StringComparison.Ordinal));
        Assert.Contains($"Published `{V13}` at `{head[..8]}`.", word.Body);
        Assert.Equal(V13, Markers.ReleaseTagOf(word.Body));
        Assert.Equal(worn, Markers.ReleaseMilestoneOf(word.Body));
        Assert.Equal(worn, rig.Board.Cards[41].Milestone);
        Assert.Null(rig.Board.Cards[42].Milestone);
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
    }

    // The analysis armed the issue for one version; its milestone is changed or taken off before the cut:
    // nothing is cut — a preview least of all — and the issue goes back to Analyze, said once.
    [TheoryOn("linux")]
    [InlineData("1.3.0", null, "This release was analyzed as `shop/v1.3.0` and asks for a preview now")]
    [InlineData("1.3.0", M14, "This release was analyzed as `shop/v1.3.0` and asks for `shop/v1.4.0` now")]
    [InlineData("preview", M13, "This release was analyzed as a preview and asks for `shop/v1.3.0` now")]
    [InlineData("1.3.0", M13, null)]
    [InlineData("preview", null, null)]
    [InlineData(null, null, null)]
    public async Task ACutWhoseIssueAsksForSomethingElseThanItsAnalysisReadIsNotMadeAndGoesBackToAnalyze(string? read, string? milestone, string? said)
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = milestone is null ? Issue(rig) : Issue(rig, milestone, scope: 41);
        if (read is not null) await rig.Board.Comment(7, $"Ready.\n\n{Markers.ReleaseAnalyzed(read)}");

        var outcome = await rig.Run(Asked());
        issue.Stage = said is null ? issue.Stage : Stages.Ready;
        await rig.Run(Asked());

        Assert.Equal(said is null ? 1 : 0, rig.Repo.Dispatched.Count);
        Assert.Equal(said is null ? Stages.InProgress : Stages.Analyze, issue.Stage);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        if (said is null) return;
        Assert.StartsWith($"release #7 was analyzed as {read} and asks for ", outcome.Summary);
        Assert.Single(issue.Comments, c => c.Body.StartsWith(said, StringComparison.Ordinal));
        Assert.Empty(rig.Suites);
    }

    // The analysis recorded the scope it read; a story joins it before the cut: nothing is cut around the
    // analysis, and the issue stays in Ready for the pass to send it back. An analysis that read the story,
    // or that recorded no scope, is cut as ever.
    [TheoryOn("linux")]
    [InlineData("41", false)]
    [InlineData("41,42", true)]
    [InlineData(null, true)]
    public async Task ACutWhoseScopeTookAStoryItsAnalysisDidNotReadIsNotMade(string? read, bool cut)
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        await Lands(rig, 42);
        rig.Board.Cards[42].Milestone = issue.Milestone;
        await rig.Board.Comment(7, $"Ready.\n\n{Markers.ReleaseAnalyzed("1.3.0")}{(read is null ? "" : $"\n{Markers.ReleaseScope(read.Split(',').Select(int.Parse))}")}");

        var outcome = await rig.Run(Asked());

        Assert.Equal(cut ? 1 : 0, rig.Repo.Dispatched.Count);
        Assert.Equal(cut ? Stages.InProgress : Stages.Ready, issue.Stage);
        Assert.Equal(!cut, outcome.Idle);
        if (!cut) Assert.Equal("release #7 is not cut: #42 joined its scope after its analysis — back to Analyze once its scope stands still", outcome.Summary);
    }

    // The plan this job came from is older than another release's start: before its cut starts the issue
    // takes the fleet's turn off the board and the locks as they stand, and while another release holds
    // it — a live job's lock is on it or on a red of its cut, or the board moved it, or a red of its cut
    // in work, within the lapse — nothing is cut and the issue stays in Ready. One that only stands
    // In-Progress holds no turn: its job's lock lapsed, nothing moved it or its red for longer, its red
    // is in a person's hold, in Backlog or behind a blocker; and neither does one a person holds, or
    // that said it published.
    [TheoryOn("linux")]
    [InlineData("running", false)]
    [InlineData("lock lapsed", true)]
    [InlineData("touched", false)]
    [InlineData("untouched", true)]
    [InlineData("red mended", false)]
    [InlineData("red touched", false)]
    [InlineData("red untouched", true)]
    [InlineData("red held", true)]
    [InlineData("red in Backlog", true)]
    [InlineData("red blocked", true)]
    [InlineData("hand", true)]
    [InlineData("published", true)]
    public async Task ACutDoesNotStartWhileAnotherReleaseHoldsTheTurn(string how, bool cut)
    {
        var now = DateTimeOffset.UtcNow;
        var locks = new PairLocks();
        using var rig = await Rig(locks);
        await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        var other = rig.Board.Add(9, "Clinic 2.0", stage: Stages.InProgress, labels: how == "hand" ? ["release", "area:clinic", "hand"] : ["release", "area:clinic"]);
        other.TouchedAt = how is "touched" or "hand" or "published" ? now.AddMinutes(-10) : now.AddMinutes(-40);
        if (how == "published") other.Comments.Add(new StoryComment(now, $"Published.\n{Markers.ReleasePublished}", "harness"));
        if (how is "running" or "lock lapsed") locks.Stories[9] = new LockHolder("box2", "release-9", "Release", now.AddMinutes(how == "running" ? -5 : -40));
        if (how.StartsWith("red", StringComparison.Ordinal))
        {
            var red = rig.Board.Add(15, RedRig.ShopRed, stage: how == "red in Backlog" ? Stages.Backlog : Stages.Analyze, labels: how == "red held" ? ["p1", "ruling"] : ["p1"]);
            red.TouchedAt = how is "red untouched" or "red mended" ? now.AddHours(-72) : now.AddMinutes(-5);
            if (how == "red blocked") red.OpenBlockers.Add(7);
            if (how == "red mended") locks.Stories[15] = new LockHolder("box2", "dev-15", "Dev", now.AddMinutes(-5));
            other.Children.Add(15);
        }

        var outcome = await rig.Run(Asked());

        Assert.Equal(cut ? 1 : 0, rig.Repo.Dispatched.Count);
        Assert.Equal(cut ? Stages.InProgress : Stages.Ready, issue.Stage);
        Assert.Equal(!cut, outcome.Idle);
        if (!cut) Assert.Equal("release #7 waits its turn behind release #9 (Clinic 2.0): one release cuts at a time", outcome.Summary);
        Assert.DoesNotContain(issue.Comments, c => c.Body.Contains("turn", StringComparison.Ordinal));
    }

    // Two machines read the same plan: the turn is taken under one lock, so while another job takes it
    // this one cuts nothing, and the job that took it lets the lock go once its issue stands In-Progress.
    [TheoryOn("linux")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheTurnIsTakenUnderOneLockAndLetGoOnceTheIssueIsInItsCut(bool taken)
    {
        var locks = new PairLocks();
        if (taken) await locks.TryAcquire(ReleaseJob.TurnLock, new LockHolder("box2", "turn-9", "Release", DateTimeOffset.UtcNow));
        var rig = new RedRig { Locks = locks };
        rig.Options.Board.ReleaseLabel = "release";
        rig.Options.Products["shop"] = new ProductOptions { Name = "Shop", Labels = ["area:shop"] };
        await rig.Start();
        using var started = rig;
        await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);

        var outcome = await rig.Run(Asked());

        Assert.Equal(taken ? 0 : 1, rig.Repo.Dispatched.Count);
        Assert.Equal(taken ? Stages.Ready : Stages.InProgress, issue.Stage);
        Assert.Equal(taken ? [ReleaseJob.TurnLock] : [], (await locks.Named()).Keys);
        if (taken) Assert.Equal("release #7 waits its turn: another release takes it now", outcome.Summary);
    }

    // A rig whose release worker publishes from this machine: its packages go to a feed.
    static async Task<RedRig> Publisher()
    {
        var rig = new RedRig();
        rig.Options.Board.ReleaseLabel = "release";
        rig.Options.Products["shop"] = new ProductOptions { Name = "Shop", Labels = ["area:shop"] };
        rig.Options.Repositories[0].Build = new BuildOptions { Solution = "Shop.sln" };
        await rig.Start(new RedRig.RigDotnet(rig));
        var token = Path.Combine(rig.Root, "token");
        await File.WriteAllTextAsync(token, "s3cret\n");
        rig.Options.Registry = new RegistryOptions { User = "acme-bot", TokenFile = token };
        rig.Options.Workers["release"].Packages = new PackagesOptions { Pack = "Shop.sln", Feed = "https://feed.example/index.json" };
        Executable.Write(Path.Combine(rig.Root, "bin", "dotnet"), "#!/bin/sh\n[ \"$1\" = pack ] || exit 0\nwhile [ $# -gt 0 ]; do if [ \"$1\" = --output ]; then out=$2; fi; shift; done\n: > \"$out/Shop.1.3.0.nupkg\"\n");
        await rig.Write("Shop.sln", "");
        return rig;
    }

    static Task<JobOutcome> Publishes(RedRig rig, Feed feed)
    {
        return new ReleaseJob(Asked(), rig.Ctx, new JobHistory(Path.Combine(rig.Root, "history"))) { Feeds = new HttpClient(feed) }.Run(1, rig.Log, CancellationToken.None);
    }

    // The job stopped after it tagged the commit and before the issue said so: the next one, though main
    // moved on, does what is missing — the page, the word, the move — and neither refuses a tag that is its
    // own nor numbers the preview again.
    [TheoryOn("linux")]
    [InlineData(M13, "shop/v1.3.0")]
    [InlineData(null, "shop/v1.0.1")]
    public async Task ACutThisMachineTaggedAndDidNotSayIsFinishedByTheNextJob(string? milestone, string tag)
    {
        using var rig = await Publisher();
        var head = await Lands(rig, 41);
        var issue = milestone is null ? Issue(rig) : Issue(rig, milestone, scope: 41);
        var feed = new Feed();
        await Publishes(rig, feed);
        issue.Comments.RemoveAll(c => c.Body.Contains(Markers.ReleasePublished, StringComparison.Ordinal));
        issue.Stage = Stages.InProgress;
        await Lands(rig, 42);

        var outcome = await Publishes(rig, feed);

        Assert.Equal($"release #7 published: {tag} stood at {head[..8]} with nothing said — its page, its word and its move are done", outcome.Summary);
        Assert.Equal(1, feed.Pushed);
        Assert.Equal([tag], rig.Repo.Pages);
        Assert.Single(issue.Comments, c => c.Body.Contains($"Published `{tag}` at `{head[..8]}`.", StringComparison.Ordinal));
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        Assert.Single((await Shell.GitOut(rig.Seed, "ls-remote", "--tags", rig.Remote)).Split('\n'), l => l.EndsWith("^{}", StringComparison.Ordinal) && !l.Contains("shop/v1.0.0", StringComparison.Ordinal));
    }

    // The job that takes it up runs where the registry's token is not: it refuses nothing — the tag is the
    // issue's own — and says what the machine lacks; one that has the token finishes it.
    [TheoryOn("linux")]
    [InlineData(M13, "shop/v1.3.0")]
    [InlineData(null, "shop/v1.0.1")]
    public async Task ACutThatStoppedAfterItsTagIsLeftByAMachineThatCannotPublishToOneThatCan(string? milestone, string tag)
    {
        using var rig = await Publisher();
        var head = await Lands(rig, 41);
        var issue = milestone is null ? Issue(rig) : Issue(rig, milestone, scope: 41);
        var feed = new Feed();
        await Publishes(rig, feed);
        issue.Comments.RemoveAll(c => c.Body.Contains(Markers.ReleasePublished, StringComparison.Ordinal));
        issue.Stage = Stages.InProgress;
        var said = issue.Comments.Count;
        var token = rig.Options.Registry.TokenFile!;
        File.Move(token, token + ".away");

        var left = await Publishes(rig, feed);

        Assert.True(left.Idle);
        Assert.False(left.Failed);
        Assert.Equal($"release #7: {tag} stands at {head[..8]} with nothing said — its page and its word are left to a machine that publishes Shop's cut, which this one does not: no registry token at {token}", left.Summary);
        Assert.Equal(said, issue.Comments.Count);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        Assert.Equal(Stages.InProgress, issue.Stage);
        Assert.Empty(rig.Repo.Dispatched);

        // Past the wait with no machine that can: the issue says so, once.
        var began = issue.Comments.FindLastIndex(c => Markers.ReleaseStartedOf(c.Body) is not null);
        issue.Comments[began] = issue.Comments[began] with { At = DateTimeOffset.UtcNow.AddMinutes(-61) };
        await Publishes(rig, feed);
        await Publishes(rig, feed);
        var stands = Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseStands(tag), StringComparison.Ordinal)).Body;
        Assert.StartsWith($"`{tag}` stands at `{head[..8]}` and this release was never said published", stands);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);

        File.Move(token + ".away", token);
        var outcome = await Publishes(rig, feed);

        Assert.Equal($"release #7 published: {tag} stood at {head[..8]} with nothing said — its page, its word and its move are done", outcome.Summary);
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // A cut that died left the product's tag on the commit a preview is cut at, with no release: the
    // preview publishes as that tag, and no second number is taken for the same commit.
    [FactOn("linux")]
    public async Task APreviewCutAtACommitTheProductsTagAlreadyStandsOnPublishesAsThatTag()
    {
        using var rig = await Publisher();
        var head = await Lands(rig, 41);
        await Shell.Git(rig.Remote, "tag", "shop/v1.0.1", head);
        var issue = Issue(rig);
        var feed = new Feed();

        var outcome = await Publishes(rig, feed);

        Assert.Equal($"release #7 published: shop/v1.0.1 stood at {head[..8]} with nothing said — its page, its word and its move are done", outcome.Summary);
        Assert.Equal(0, feed.Pushed);
        Assert.Equal(["shop/v1.0.1"], rig.Repo.Pages);
        Assert.DoesNotContain("shop/v1.0.2", await Shell.GitOut(rig.Seed, "ls-remote", "--tags", rig.Remote));
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // With `hand` off an overdue press, a tag the workflow left on the commit with no release is that run
    // stopped halfway: the workflow is pressed again at that commit, wherever main stands, and no tag is refused.
    [FactOn("linux")]
    public async Task ATagTheWorkflowLeftWithNoReleaseIsPressedAgainAtItsCommitOnceTheHandIsOff()
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        await rig.Run(Asked());
        Ages(issue, TimeSpan.FromMinutes(61));
        await rig.Run(Asked());
        await Shell.Git(rig.Remote, "tag", V13, head);
        await Lands(rig, 42);
        await rig.Board.RemoveLabel(7, Labels.Hand);

        var outcome = await rig.Run(Asked());
        var waits = await rig.Run(Asked());

        Assert.Equal($"release #7: {V13} stands at {head[..8]} with no release — release-shop.yml pressed again there", outcome.Summary);
        Assert.Equal([("release-shop.yml", $"{{ tested_sha = {head}, version = 1.3.0 }}"), ("release-shop.yml", $"{{ tested_sha = {head}, version = 1.3.0 }}")], rig.Repo.Dispatched);
        Assert.DoesNotContain(Labels.Hand, issue.Labels);
        Assert.DoesNotContain("is tagged already", Said(issue));
        Assert.True(waits.Idle, waits.Summary);
        Assert.Equal(Stages.InProgress, issue.Stage);
    }

    // Where this machine publishes (the worker's Packages) no workflow is pressed: the packages go to the
    // feed, the commit is tagged with the issue's version, and the issue says so and waits to be walked.
    [FactOn("linux")]
    public async Task WhereThisMachinePublishesTheTagIsTheIssuesVersionAndTheIssueSaysIt()
    {
        using var rig = await Publisher();
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        var feed = new Feed();
        var job = new ReleaseJob(Asked(), rig.Ctx, new JobHistory(Path.Combine(rig.Root, "history"))) { Feeds = new HttpClient(feed) };

        var outcome = await job.Run(1, rig.Log, CancellationToken.None);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal($"suite green at {head[..8]} — shop/v1.3.0 published", outcome.Summary);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Equal(1, feed.Pushed);
        Assert.Contains($"{head}\trefs/tags/shop/v1.3.0^{{}}", await Shell.GitOut(rig.Seed, "ls-remote", "--tags", rig.Remote));
        Assert.Equal([("shop/v1.3.0", "Shop.1.3.0.nupkg")], rig.Repo.Attached);
        Assert.Contains($"Published `shop/v1.3.0` at `{head[..8]}`.", Said(issue));
        Assert.Contains(Markers.ReleasePublished, Said(issue));
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.Null(issue.ClosedAt);
        Assert.Contains(rig.Repo.Marks, m => m.Context == Markers.CutContext("shop") && m.Ok);
    }

    sealed class Feed : HttpMessageHandler
    {
        public int Pushed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Method == HttpMethod.Put) Pushed++;
            var body = request.Method == HttpMethod.Get ? """{ "version": "3.0.0", "resources": [ { "@id": "https://feed.example/push", "@type": "PackagePublish/2.0.0" } ] }""" : "";
            return Task.FromResult(new HttpResponseMessage(request.Method == HttpMethod.Get ? HttpStatusCode.OK : HttpStatusCode.Created) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    // A red whose release another job holds is that job's: this one neither mends it nor cuts beside it.
    [FactOn("linux")]
    public async Task ARedWhoseReleaseIsAnotherJobsIsLeftToIt()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var broken = await rig.Break();
        await rig.Push(broken, "release/shop/20261222");
        var red = rig.Red(broken, TimeSpan.FromMinutes(20), Stages.Merged);
        var issue = Issue(rig, M13, stage: Stages.InProgress, scope: 41);
        issue.Children.Add(5);
        issue.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Its suite went red.\n{Markers.ReleaseRed(5)}", "harness"));
        await rig.Write($"tests/{Price}", "green, now 2\n");
        await rig.Land();
        rig.Ctx.Acquire = (_, story) => Task.FromResult(story != 7);

        var outcome = await rig.Run(rig.GoesOn(5));

        Assert.True(outcome.Idle, outcome.Summary);
        Assert.Equal("release #7, whose red #5 is, is another job's: #5 waits for it", outcome.Summary);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Null(red.ClosedAt);
        Assert.Equal(Stages.InProgress, issue.Stage);
    }

    // A person's hold on the release stops its cut, not its red's mend: lifted, the release is cut again.
    [TheoryOn("linux")]
    [InlineData(Labels.Hand)]
    [InlineData(Labels.Ruling)]
    public async Task AReleaseAPersonHoldsIsNotPublishedByItsRedsJobAndIsCutOnceTheHoldIsLifted(string hold)
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var broken = await rig.Break();
        await rig.Push(broken, "release/shop/20261222");
        var red = rig.Red(broken, TimeSpan.FromMinutes(20), Stages.Merged);
        var issue = Issue(rig, M13, stage: Stages.InProgress, scope: 41);
        issue.Children.Add(5);
        issue.Comments.Add(new StoryComment(DateTimeOffset.UtcNow, $"Its suite went red.\n{Markers.ReleaseRed(5)}", "harness"));
        issue.Labels.Add(hold);
        await rig.Write($"tests/{Price}", "green, now 2\n");
        var head = await rig.Land();

        var held = await rig.Run(rig.GoesOn(5));
        var dispatched = rig.Repo.Dispatched.Count;
        issue.Labels.Remove(hold);
        var cut = await rig.Run(Asked());

        Assert.False(held.Failed, held.Summary);
        Assert.Contains($"release #7 waits under `{hold}`: nothing is cut", held.Summary);
        Assert.Equal(0, dispatched);
        Assert.NotNull(red.ClosedAt);
        Assert.Single(issue.Comments, c => c.Body.Contains($"This release wears `{hold}`", StringComparison.Ordinal));
        Assert.False(cut.Failed, cut.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.3.0 }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Equal(head, Pressed(issue));
    }

    // A story given the release's milestone after its cut began is not in what published: it loses the milestone.
    [FactOn("linux")]
    public async Task OnPublishingTheStoriesItDidNotShipLoseItsMilestoneAndAreNamed()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        rig.Board.StageRead = (story, _) =>
        {
            if (!rig.Board.Cards.ContainsKey(42)) rig.Board.Add(42, "came late", stage: Stages.Ready, labels: ["area:shop"]).Milestone = issue.Milestone;
            return Task.FromResult(rig.Board.Cards[story].Stage);
        };

        await rig.Run(Asked());
        await Out(rig, V13);

        Assert.Contains("**Not in this version:** #42 — their work is not in what was cut, and they no longer wear its milestone.", Said(issue));
        Assert.Null(rig.Board.Cards[42].Milestone);
        Assert.Equal(issue.Milestone, rig.Board.Cards[41].Milestone);
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // An epic of the version with a story that wears a later version's milestone: that story neither holds
    // the cut nor takes the epic off the version it published in.
    [FactOn("linux")]
    public async Task AnEpicWithAStoryOfALaterVersionIsCutAndKeepsItsMilestone()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var later = rig.Board.Add(42, "for the next version", stage: Stages.Ready, labels: ["area:shop"]);
        later.Milestone = rig.Board.Titled(M14).Number;
        var epic = rig.Board.Add(50, "an epic of two versions", stage: Stages.Backlog, labels: ["area:shop"]);
        epic.Children.AddRange([41, 42]);
        var issue = Issue(rig, M13, scope: 50);

        var pressed = await rig.Run(Asked());
        await Out(rig, V13);

        Assert.False(pressed.Failed, pressed.Summary);
        Assert.Single(rig.Repo.Dispatched);
        Assert.Equal(issue.Milestone, epic.Milestone);
        Assert.DoesNotContain("Not in this version", Said(issue));
        Assert.Equal(Stages.Qa, issue.Stage);
    }

    // The version is out whatever the board refuses afterwards: the issue says so before anything leaves it.
    [FactOn("linux")]
    public async Task APublishedVersionIsSaidOnItsIssueThoughTheStoryItDidNotShipCannotBeTakenOff()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        var late = rig.Board.Add(42, "came late", stage: Stages.Ready, labels: ["area:shop"]);
        rig.Board.StageRead = (story, _) =>
        {
            late.Milestone = issue.Milestone;
            return Task.FromResult(rig.Board.Cards[story].Stage);
        };
        rig.Board.NextSetMilestoneThrows = new ProviderException("the board refused", 502);

        await rig.Run(Asked());
        var outcome = await Out(rig, V13);

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Contains(Markers.ReleasePublished, Said(issue));
        Assert.Equal(Stages.Qa, issue.Stage);
        Assert.Equal(issue.Milestone, late.Milestone);
        Assert.DoesNotContain("Not in this version", Said(issue));
    }

    [FactOn("linux")]
    public async Task AReleaseReopenedAfterPublishingIsRefusedOnceAndNeverCutAgain()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        var issue = Issue(rig);
        await rig.Run(Asked());
        await Out(rig, "shop/v1.0.1");
        await rig.Board.Reopen(7);
        issue.Stage = Stages.Ready;
        await Lands(rig, 42);

        var outcome = await rig.Run(Asked());
        await rig.Board.RemoveLabel(7, Labels.Hand);
        await rig.Run(Asked());

        Assert.True(outcome.Failed);
        Assert.Single(rig.Repo.Dispatched);
        Assert.Single(issue.Comments, c => c.Body.Contains("it published already, and a release is cut once", StringComparison.Ordinal));
        Assert.Contains(Labels.Hand, issue.Labels);
    }

    // The cut holds every story of the scope: the check its worker needs is asked for on main's head when
    // its newest verdict stands on a commit that does not, and the cut waits for that green.
    [FactOn("linux")]
    public async Task TheCheckItsWorkerNeedsIsAskedForWhereItsVerdictDoesNotHoldTheScope()
    {
        using var rig = await Rig();
        var first = await rig.Head("main");
        var head = await Lands(rig, 41);
        var issue = Issue(rig, M13, scope: 41);
        rig.Options.Workers["release"].Needs = "Integration";
        rig.Repo.Marks.Add(new StatusMark(first!, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));

        var waits = await rig.Run(Asked());
        var asked = rig.Repo.Marks.Where(m => m.Context == Markers.AskedContext("integration")).ToList();
        var still = await rig.Run(Asked());
        var stood = issue.Stage;
        rig.Repo.Marks.Add(new StatusMark(head, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        var cut = await rig.Run(Asked());

        Assert.True(waits.Idle);
        Assert.Equal($"Integration's suite has no verdict on a commit that holds release #7's scope: asked for at {head[..8]} — shop's cut waits for its green", waits.Summary);
        Assert.Equal(head, Assert.Single(asked).Sha);
        Assert.Equal(Stages.Ready, stood);
        Assert.True(still.Idle);
        Assert.Single(rig.Repo.Marks, m => m.Context == Markers.AskedContext("integration"));
        Assert.False(cut.Failed, cut.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.3.0 }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Equal(head, Pressed(issue));
    }

    // A story left under a closed release issue of the milestone, or under a closed red of it, is in the
    // release's scope for its job as for its analysis and the pass: the check's green on a commit older
    // than that story's merge says nothing of the cut, which is pressed where the scope is whole. Such a
    // story alone is a scope: the release is no preview.
    [TheoryOn("linux")]
    [InlineData("release", true)]
    [InlineData("red", true)]
    [InlineData("red", false)]
    public async Task TheCutHoldsTheMergeOfAStoryLeftUnderAClosedIssueOfTheMilestone(string under, bool beside)
    {
        using var rig = await Rig();
        var before = await Lands(rig, 41);
        var issue = beside ? Issue(rig, M13, scope: 41) : Issue(rig, M13);
        var head = await Lands(rig, 21);
        var closed = rig.Board.Add(30, under == "red" ? RedRig.ShopRed : "Shop, sent once and closed", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow, labels: under == "red" ? ["p1"] : ["release", "area:shop"]);
        closed.Milestone = issue.Milestone;
        closed.Children.Add(21);
        rig.Options.Workers["release"].Needs = "Integration";
        rig.Repo.Marks.Add(new StatusMark(before, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));

        var brief = await ReleaseBrief.Read(rig.Ctx, 7, default);
        var waits = await rig.Run(Asked());
        var pressed = rig.Repo.Dispatched.Count;
        rig.Repo.Marks.Add(new StatusMark(head, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        var cut = await rig.Run(Asked());

        Assert.Equal(beside ? [21, 41] : [21], brief!.Tree.InScope(brief.Issue));
        Assert.Equal(beside ? [21, 41] : [21], brief.Scope().Order());
        Assert.True(waits.Idle);
        Assert.Equal($"Integration's suite has no verdict on a commit that holds release #7's scope: asked for at {head[..8]} — shop's cut waits for its green", waits.Summary);
        Assert.Equal(0, pressed);
        Assert.False(cut.Failed, cut.Summary);
        Assert.Equal(head, Pressed(issue));
    }

    // A `feat` since shop/v1.0.0 would number the day's cut 1.1.0: the version an open milestone asks for is
    // that milestone's — its release issue filed or not yet — so the cut takes the newest tag's next patch,
    // and none when that is the asked one. The open stamp of a cut already made asks for nothing.
    [TheoryOn("linux")]
    [InlineData("1.1", true, "1.0.1")]
    [InlineData("1.1", false, "1.0.1")]
    [InlineData("1.2", true, "")]
    [InlineData("2.0", false, "")]
    [InlineData("1.0.1", true, null)]
    [InlineData("1.0.1", false, null)]
    [InlineData("1.0", false, "")]
    [InlineData("0.9.4", false, "")]
    public async Task AnAutomaticCutNeverTakesNorPassesTheVersionAnOpenMilestoneAsksFor(string asked, bool filed, string? sent)
    {
        using var rig = await Rig();
        await rig.Write("shop/later.txt", "later");
        var head = await rig.Commit("feat(shop): later (#41)");
        rig.Board.Plan("clinic/v1.0.1");
        rig.Board.Plan($"shop/v{asked}");
        if (filed) Issue(rig, $"shop/v{asked}", stage: Stages.Backlog);

        var outcome = await rig.Run(rig.DaysCut());

        if (sent is null)
        {
            Assert.True(outcome.Idle, outcome.Summary);
            Assert.Equal($"{(filed ? "release #7" : "the milestone `shop/v1.0.1`")} asks for shop 1.0.1, the next number after shop/v1.0.0: no automatic cut of shop is numbered until it publishes", outcome.Summary);
            Assert.Empty(rig.Repo.Dispatched);
            Assert.Empty(rig.Suites);
            return;
        }
        Assert.Equal(("release-shop.yml", sent.Length == 0 ? $"{{ tested_sha = {head} }}" : $"{{ tested_sha = {head}, version = {sent} }}"), Assert.Single(rig.Repo.Dispatched));
    }

    // The head went red and the workflow is pressed on the last green: it is told the same number the
    // green head would have been, so on its own it does not take the version the milestone asks for.
    [TheoryOn("linux")]
    [InlineData("1.1", "1.0.1")]
    [InlineData("2.0", "")]
    public async Task ARedAutomaticCutSendsItsLastGreenUnderTheVersionAnOpenMilestoneAsksFor(string asked, string sent)
    {
        using var rig = await Rig();
        await rig.Write("shop/later.txt", "later");
        var green = await rig.Commit("feat(shop): later (#41)");
        rig.Repo.Marks.Add(new StatusMark(green, Markers.SuiteContext("shop"), true, DateTimeOffset.UtcNow));
        await rig.Break();
        rig.Board.Plan($"shop/v{asked}");
        rig.Seats.Analyst = (_, _) => Task.CompletedTask;

        await rig.Run(rig.DaysCut());

        Assert.Equal(("release-shop.yml", sent.Length == 0 ? $"{{ tested_sha = {green} }}" : $"{{ tested_sha = {green}, version = {sent} }}"), rig.Repo.Dispatched[0]);
    }

    // A red of the check is mended by its failed tests alone, which leaves no green: behind main's head it
    // says nothing of the head, though the commit it stands on holds the whole scope.
    [FactOn("linux")]
    public async Task ARedVerdictOfTheCheckBehindMainsHeadIsAskedForAgainThere()
    {
        using var rig = await Rig();
        var landed = await Lands(rig, 41);
        Issue(rig, M13, scope: 41);
        rig.Options.Workers["release"].Needs = "Integration";
        rig.Repo.Marks.Add(new StatusMark(landed, Markers.SuiteContext("integration"), false, DateTimeOffset.UtcNow));
        var red = await rig.Run(Asked());
        await rig.Write("docs/later.txt", "later");
        var head = await rig.Commit("docs: later");

        var asks = await rig.Run(Asked());

        Assert.Equal($"Integration's suite is red at {landed[..8]} — shop's cut waits for its green", red.Summary);
        Assert.True(asks.Idle);
        Assert.Equal($"Integration's suite has no verdict on a commit that holds release #7's scope: asked for at {head[..8]} — shop's cut waits for its green", asks.Summary);
        Assert.Equal(head, Assert.Single(rig.Repo.Marks, m => m.Context == Markers.AskedContext("integration")).Sha);
    }

    // The check stands green on a commit where the product's own suite went red: cut there again, the release would
    // wait for a head that commit never becomes. With the red's fix on main's head the check is asked for there, now.
    [TheoryOn("linux")]
    [InlineData("fixed")]
    [InlineData("open")]
    [InlineData("still")]
    public async Task AReleaseIsNotCutAgainWhereItsSuiteWentRedAndAsksItsCheckOnTheHeadThatHoldsTheFix(string red)
    {
        using var rig = await Rig();
        var landed = await Lands(rig, 41);
        Issue(rig, M13, scope: 41);
        rig.Options.Workers["release"].Needs = "Integration";
        rig.Repo.Marks.Add(new StatusMark(landed, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        rig.Repo.Marks.Add(new StatusMark(landed, Markers.SuiteContext("shop"), false, DateTimeOffset.UtcNow));
        rig.Board.Add(90, "Regression red on main (Shop)", stage: red == "fixed" ? Stages.Merged : Stages.Analyze, labels: ["area:shop"]);
        var head = landed;
        if (red == "fixed")
        {
            await rig.Write("shop/90.txt", "fixed\n");
            head = await rig.Land("app#90: fix: the price", 99, 90);
        }
        else if (red == "open")
        {
            await rig.Write("docs/later.txt", "later");
            head = await rig.Commit("docs: later");
        }

        var outcome = await rig.Run(Asked());

        Assert.True(outcome.Idle);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.Equal(red == "fixed" ? [head] : [], rig.Repo.Marks.Where(m => m.Context == Markers.AskedContext("integration")).Select(m => m.Sha));
        Assert.Equal(red switch
        {
            "fixed" => $"Shop's suite went red at {landed[..8]}, where Integration's suite stands green: Integration asked for at {head[..8]}, which holds the red's fix — shop's cut waits for its green",
            "open" => $"Shop's suite went red at {landed[..8]}, where Integration's suite stands green: release #7 waits for the fix of #90 on main",
            _ => $"the suite is already red at {landed[..8]} — waits for a new head",
        }, outcome.Summary);
    }

    // The commit the version would be cut at already carries another tag of the product: the workflow publishes
    // nothing there. With something new for the product on main's head the check is asked for there; with nothing
    // new, the release would publish a build that is out, said once, for a hand. A pre-release holds no commit
    // against a version: the build it published is cut as the version.
    [FactOn("linux")]
    public async Task AVersionIsCutOnACommitThatCarriesOnlyAPreReleaseOfItsProduct()
    {
        using var rig = await Rig();
        var head = await Lands(rig, 41);
        await Shell.Git(rig.Seed, "push", "-q", "origin", $"{head}:refs/tags/shop/v1.3.0-rc.1");
        Issue(rig, M13, scope: 41);

        var outcome = await rig.Run(Asked());

        Assert.False(outcome.Failed, outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.3.0 }}"), Assert.Single(rig.Repo.Dispatched));
    }

    [TheoryOn("linux")]
    [InlineData(false, "none")]
    [InlineData(true, "shop")]
    [InlineData(true, "docs")]
    public async Task AVersionIsNotCutOnACommitThatAlreadyCarriesATagOfItsProduct(bool needs, string moved)
    {
        using var rig = await Rig();
        var landed = await Lands(rig, 41);
        await Shell.Git(rig.Seed, "push", "-q", "origin", $"{landed}:refs/tags/shop/v1.0.1");
        var issue = Issue(rig, M13, scope: 41);
        if (needs)
        {
            rig.Options.Workers["release"].Needs = "Integration";
            rig.Repo.Marks.Add(new StatusMark(landed, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        }
        var head = landed;
        if (moved == "shop") head = await Lands(rig, 42);
        if (moved == "docs")
        {
            await rig.Write("docs/later.txt", "later");
            head = await rig.Commit("docs: later");
        }

        var outcome = await rig.Run(Asked());
        await rig.Run(Asked());

        Assert.Empty(rig.Repo.Dispatched);
        if (moved == "shop")
        {
            Assert.Equal($"Integration's suite stands green at {landed[..8]}, already published as shop/v1.0.1: asked for at {head[..8]} — shop's cut waits for its green", outcome.Summary);
            Assert.Equal(head, Assert.Single(rig.Repo.Marks, m => m.Context == Markers.AskedContext("integration")).Sha);
            Assert.DoesNotContain(Labels.Hand, issue.Labels);
        }
        else
        {
            Assert.Contains(Labels.Hand, issue.Labels);
            Assert.Single(issue.Comments, c => c.Body.Contains($"`{landed[..8]}` was already published as `shop/v1.0.1`, and `main` holds nothing new for shop since", StringComparison.Ordinal));
        }
    }

    // A preview names no story, so no commit holds its scope more than another: an old green of the check
    // says nothing of what it would cut.
    [FactOn("linux")]
    public async Task AReleaseWithNoScopeAsksItsCheckOnceAndIsCutAtTheFirstGreenFromThere()
    {
        using var rig = await Rig();
        var first = await rig.Head("main");
        rig.Options.Workers["release"].Needs = "Integration";
        rig.Repo.Marks.Add(new StatusMark(first!, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        var asked = await Lands(rig, 41);
        var issue = Issue(rig);

        var waits = await rig.Run(Asked());
        var later = await Lands(rig, 42);
        var still = await rig.Run(Asked());
        rig.Repo.Marks.Add(new StatusMark(later, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        await Lands(rig, 43);
        var cut = await rig.Run(Asked());

        Assert.True(waits.Idle);
        Assert.Equal($"Integration's suite has no green from {asked[..8]} on, where release #7 asked for it — shop's cut waits for it", still.Summary);
        Assert.Equal(asked, Assert.Single(rig.Repo.Marks, m => m.Context == Markers.AskedContext("integration")).Sha);
        Assert.Single(issue.Comments, c => c.Body.Contains(Markers.ReleaseAsked(asked), StringComparison.Ordinal));
        Assert.False(cut.Failed, cut.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {later} }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Equal(later, Pressed(issue));
    }

    // The stories of a closed epic that wears the milestone are the release's scope as any other: the
    // verdict of the check must stand on a commit that holds what each landed, and one still open holds the cut.
    [FactOn("linux")]
    public async Task WhatHangsFromAClosedEpicOfTheReleaseIsItsScope()
    {
        using var rig = await Rig();
        var first = await rig.Head("main");
        rig.Options.Workers["release"].Needs = "Integration";
        rig.Repo.Marks.Add(new StatusMark(first!, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        var head = await Lands(rig, 41);
        rig.Board.Cards[41].ClosedAt = DateTimeOffset.UtcNow;
        var epic = rig.Board.Add(5, "an epic", stage: Stages.Closed, closedAt: DateTimeOffset.UtcNow);
        epic.Children.Add(41);
        Issue(rig, M13, scope: 5);

        var asks = await rig.Run(Asked());
        rig.Board.Add(42, "a story still open", labels: ["area:shop"]);
        epic.Children.Add(42);
        rig.Repo.Marks.Add(new StatusMark(head, Markers.SuiteContext("integration"), true, DateTimeOffset.UtcNow));
        var waits = await rig.Run(Asked());

        Assert.Equal($"Integration's suite has no verdict on a commit that holds release #7's scope: asked for at {head[..8]} — shop's cut waits for its green", asks.Summary);
        Assert.True(waits.Idle, waits.Summary);
        Assert.Contains("waits for #42", waits.Summary);
        Assert.Empty(rig.Repo.Dispatched);
        Assert.DoesNotContain(41, rig.Board.Asked);
    }

    // The issue's cut is the product's cut of the round: the day's cut, due beside it, cuts nothing again.
    [FactOn("linux")]
    public async Task TheDaysCutOfTheRoundFindsTheMarkAnIssuesCutLeft()
    {
        using var rig = await Rig();
        await Lands(rig, 41);
        Issue(rig, M13, scope: 41);
        await rig.Run(Asked());

        var outcome = await rig.Run(rig.DaysCut());

        Assert.Contains(rig.Repo.Marks, m => m.Context == Markers.CutContext("shop") && m.Ok);
        Assert.Equal("shop's cut of this round was already tried — nothing to do", outcome.Summary);
        Assert.Single(rig.Repo.Dispatched);
    }

    [FactOn("linux")]
    public async Task APreviewIsNumberedUnderTheVersionAnotherReleaseAsksFor()
    {
        using var rig = await Rig();
        await rig.Write("shop/later.txt", "later");
        var head = await rig.Commit("feat(shop): later (#41)");
        Issue(rig, "shop/v1.1", stage: Stages.Backlog);
        var preview = Issue(rig, n: 8);

        await rig.Run(Asked(8));
        await Out(rig, "shop/v1.0.1", 8);

        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head}, version = 1.0.1 }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Contains(Markers.ReleaseDispatched(head, "1.0.1", "shop/v1.0.0"), Said(preview));
        Assert.NotNull(preview.ClosedAt);
    }

    [FactOn("linux")]
    public async Task WithNoReleaseLabelTheDaysCutIsWhatItWas()
    {
        using var rig = new RedRig();
        await rig.Start();
        await rig.Write("shop/later.txt", "later");
        var head = await rig.Commit("feat(shop): later (#41)");

        var outcome = await rig.Run(rig.DaysCut());

        Assert.Equal($"suite green at {head[..8]} — release-shop.yml dispatched", outcome.Summary);
        Assert.Equal(("release-shop.yml", $"{{ tested_sha = {head} }}"), Assert.Single(rig.Repo.Dispatched));
        Assert.Empty(rig.Board.Cards);
    }
}
