// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// The calls the Harness depends on, against the real GitHub, whose answers a fake only repeats: run by
// filter with a token and a repository (the Harness's README). Each test writes under a name of its own.
public class GitHubLiveTests
{
    [FactWithGitHub]
    public Task ALockIsTakenOnceRenewedReadByAnotherReaderAndReleased()
    {
        return GitHubLiveRun.Do(async run =>
        {
            var main = await run.DefaultBranch();
            var mine = new RefLock(run.Client, run.Repo, run.Name, main);
            var others = new RefLock(run.NewClient(), run.Repo, run.Name, main);
            var me = new LockHolder("box", "job1", "Dev", DateTimeOffset.UtcNow, "aaaa");
            var other = new LockHolder("far", "job2", "Dev", DateTimeOffset.UtcNow, "zzzz");
            run.Ref($"locks/{run.Name}-1");

            Assert.True(await mine.TryAcquire(1, me));
            Assert.False(await others.TryAcquire(1, other));
            // A tag's holder is kept for the process: each read here is of a tag nobody read before it.
            await run.Until(async () => await others.Holder(1) == me, "the other reader sees the holder");

            var renewed = me with { At = me.At.AddMinutes(1) };
            Assert.True(await mine.Renew(1, renewed));
            await run.Until(async () => await others.Holder(1) == renewed, "the other reader sees the renewal");
            await run.Until(async () => (await others.Holders()).GetValueOrDefault(1) == renewed, "the listing holds the lock");

            Assert.False(await others.Renew(1, other));
            Assert.False(await others.Release(1, other));
            Assert.True(await mine.Release(1, me));
            await run.Until(async () => await others.Holder(1) is null, "the lock is gone");
        });
    }

    [FactWithGitHub]
    public Task ALabelIsCreatedOnceCreatedAgainPutOnAnIssueAndTakenOff()
    {
        return GitHubLiveRun.Do(async run =>
        {
            var board = run.Board();
            await board.CreateLabel(run.Name);
            await board.CreateLabel(run.Name);
            await board.CreateLabel(run.Name.ToUpperInvariant());
            // By its own address: the listing may lag a write.
            Assert.Equal(run.Name, (await run.Client.Get($"repos/{run.Repo}/labels/{run.Name}")).GetProperty("name").GetString());

            var issue = await run.Issue(board);
            await board.AddLabels(issue, run.Name);
            await run.Until(async () => (await board.Labels(issue)).Contains(run.Name), "the issue wears the label");
            await board.RemoveLabel(issue, run.Name);
            await run.Until(async () => !(await board.Labels(issue)).Contains(run.Name), "the label is off the issue");
        });
    }

    // Pending first, never failure: the statuses read are the default branch's, and a red there is the fleet's to see.
    [FactWithGitHub]
    public Task AStatusIsWrittenAndReadBackAsTheNewestOfItsContext()
    {
        return GitHubLiveRun.Do(async run =>
        {
            var repo = run.Repository(await run.DefaultBranch());
            var sha = await repo.Head(repo.DefaultBranch);
            run.Status(sha);

            await repo.SetStatus(sha, run.Name, "pending", "a harness live test");
            await run.Until(async () => StatusMark.NewestOrPending(await repo.Statuses(), run.Name) is { Pending: true } mark && mark.Sha == sha, "the pending mark is the newest");

            await repo.SetStatus(sha, run.Name, "success", "a harness live test");
            await run.Until(async () => StatusMark.Newest(await repo.Statuses(), run.Name) is { Ok: true } mark && mark.Sha == sha, "the success is the newest");
        });
    }

    [FactWithGitHub]
    public Task ACommentIsPostedAndReadWithItsAuthorAndItsTime()
    {
        return GitHubLiveRun.Do(async run =>
        {
            var board = run.Board();
            var issue = await run.Issue(board);

            await board.Comment(issue, $"{run.Name}: a comment");
            await run.Until(async () => (await board.Comments(issue)).Count > 0, "the comment is read");

            var comment = Assert.Single(await board.Comments(issue));
            Assert.Equal($"{run.Name}: a comment", comment.Body);
            // The issue's author is the same token's: `GET user` is not for an Actions job's.
            var opened = await run.Client.Get($"repos/{run.Repo}/issues/{issue}");
            Assert.Equal(opened.GetProperty("user").GetProperty("login").GetString(), comment.Author);
            var created = opened.GetProperty("created_at").GetDateTimeOffset();
            Assert.InRange(comment.At, created, created.AddMinutes(5));
        });
    }

    [FactWithGitHub]
    public Task AnIssueHungUnderAnotherIsReadAsItsSubIssueAndReadsItAsItsParent()
    {
        return GitHubLiveRun.Do(async run =>
        {
            var board = run.Board();
            var parent = await run.Issue(board);
            var child = await run.Issue(board);
            Assert.Null(await board.Parent(child));
            Assert.Empty(await board.SubIssues(parent));

            await board.AddChild(parent, child);

            await run.Until(async () => (await board.SubIssues(parent)).Count > 0, "the parent lists its sub-issue");
            Assert.Equal([new FamilyStory(child, run.Name, true)], await board.SubIssues(parent));
            await run.Until(async () => await board.Parent(child) is not null, "the sub-issue reads its parent");
            Assert.Equal(new FamilyStory(parent, run.Name, true), await board.Parent(child));
        });
    }

    [FactWithGitHub]
    public Task APrIsRefusedAMergeWithAnOldShaAndMergedWithItsHeads()
    {
        return GitHubLiveRun.Do(async run =>
        {
            var file = await run.File();
            var onto = run.Branch("base");
            var old = await run.Repository(await run.DefaultBranch()).Commit(onto, file, "base\n", run.Message);
            var repo = run.Repository(onto);
            var branch = run.Branch("head");
            var head = await repo.Commit(branch, file, "head\n", run.Message);

            var number = await run.Pr(repo, branch);
            await run.Mergeable(number);
            var pr = await repo.Pr(number);
            Assert.True(pr.Open);
            Assert.False(pr.Merged);
            Assert.False(pr.Conflicting);
            Assert.Equal((branch, head, onto), (pr.HeadRef, pr.HeadSha, pr.Base));

            // The commit the head's branch was opened at.
            var e = await Assert.ThrowsAsync<GitHubException>(() => repo.Merge(number, old));
            Assert.Equal(HttpStatusCode.Conflict, e.HttpStatus);
            Assert.False((await repo.Pr(number)).Merged);

            await repo.Merge(number, head);
            await run.Until(async () => await repo.Pr(number) is { Merged: true, Open: false }, "the PR reads as merged");
            Assert.Equal("head\n", await repo.FileAt(file, onto));
        });
    }

    [FactWithGitHub]
    public Task APrThatConflictsReadsAsConflicting()
    {
        return GitHubLiveRun.Do(async run =>
        {
            var file = await run.File();
            var repo = run.Repository(await run.DefaultBranch());
            var onto = run.Branch("base");
            var branch = run.Branch("head");
            await repo.Commit(onto, file, "one side\n", run.Message);
            await repo.Commit(branch, file, "the other side\n", run.Message);

            var number = await run.Pr(repo, branch, onto);

            await run.Until(async () => (await repo.Pr(number)).Conflicting, "GitHub worked the conflict out");
        });
    }
}
