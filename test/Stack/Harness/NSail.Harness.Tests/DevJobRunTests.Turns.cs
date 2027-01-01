// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Board;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;

namespace NSail.Harness.Tests;

// A voyage that pushed nothing and whose last request for a build turn was never granted is the machine's failure:
// said so, with its wait, and no dead voyage. One that got its turns, or asked for none, is the story's.
public partial class DevJobRunTests
{
    const string Builder = "dev-1";

    static DateTimeOffset Ago(int minutes)
    {
        return DateTimeOffset.UtcNow.AddMinutes(-minutes);
    }

    // A request its shell cut: it waits from `minutes` ago and leaves the line.
    static async Task CutRequest(BuildLeases leases, int minutes)
    {
        using var shell = new CancellationTokenSource();
        var asked = leases.Acquire(Builder, 9, BuildTurn.Lane, shell.Token, Ago(minutes));
        Assert.False(asked.IsCompleted);
        await shell.CancelAsync();
        await Assert.ThrowsAsync<TaskCanceledException>(() => asked);
    }

    // The machine's one turn held by a gate all along: asked 50 minutes before the end, cut, asked again, cut.
    static async Task NeverGranted(BuildLeases leases)
    {
        if (leases.Held == 0) await leases.Acquire("gate-9", 1, BuildTurn.Gate, default, Ago(60));
        await CutRequest(leases, 50);
        await CutRequest(leases, 40);
    }

    // A turn taken and given back first, then the gate's: the wait counts from the first request after that grant.
    static async Task GrantedThenNever(BuildLeases leases)
    {
        var turn = await leases.Acquire(Builder, 9, BuildTurn.Lane, default, Ago(90));
        leases.Release(turn.Id, Ago(80));
        await NeverGranted(leases);
    }

    [Theory]
    [InlineData("handoff.md", 0, false, false, "HandedOff")]
    [InlineData("handoff.md", 0, false, true, "HandedOff")]
    [InlineData(null, 1, false, false, "Unfinished")]
    [InlineData(null, 143, true, false, "Unfinished")]
    [InlineData(null, 1, false, true, "Unfinished")]
    public async Task AVoyageWhoseLastRequestForATurnWasNeverGrantedIsTheMachinesAndNeverStalls(string? file, int exit, bool timedOut, bool grantedBefore, string evt)
    {
        await Seed();
        var board = Board();

        for (var i = 1; i <= 3; i++)
        {
            var leases = new BuildLeases(1);
            var seat = new Acting(_ => grantedBefore ? GrantedThenNever(leases) : NeverGranted(leases), file: file, exit: exit, timedOut: timedOut);
            var before = DateTimeOffset.UtcNow;

            var outcome = await Run(seat, board, new Lines(), leases: leases);

            Assert.Same(JobEnding.NoBuildTurn, JobEnding.Of(outcome, WorkKind.Dev));
            Assert.False(outcome.Failed);
            Assert.Equal(evt, outcome.Event);
            Assert.Equal(Stages.Ready, WorkerTypesMove(evt));
            Assert.InRange(outcome.HeldUntil!.Value, before.AddHours(2), DateTimeOffset.UtcNow.AddHours(2));
            Assert.Equal(i, board.Cards[1].Comments.Count);
        }
        Assert.DoesNotContain(Labels.Stalled, board.Cards[1].Labels);
        Assert.All(board.Cards[1].Comments, c =>
        {
            Assert.DoesNotContain(Markers.Voyage, c.Body, StringComparison.Ordinal);
            Assert.Contains($"{new HarnessOptions().Machine} gave this voyage no build turn: it waited 50 min", c.Body, StringComparison.Ordinal);
            Assert.DoesNotContain(Markers.Sailed, c.Body, StringComparison.Ordinal);
            Assert.Contains(Markers.Uncounted, c.Body, StringComparison.Ordinal);
            Assert.Equal(file is not null, c.Body.Contains("The words.", StringComparison.Ordinal));
        });
    }

    static string? WorkerTypesMove(string evt)
    {
        return Workers.WorkerTypes.Of(WorkKind.Dev)!.Defaults[evt].Single(a => a.MoveTo is not null).MoveTo;
    }

    // The request of a process the story's last voyage left behind is not this one's.
    [Fact]
    public async Task ARequestFromBeforeTheVoyageIsNotItsOwn()
    {
        await Seed();
        var leases = new BuildLeases(1);
        await NeverGranted(leases);

        var outcome = await Run(new Asking("handoff.md", "Nothing to change yet."), Board(), new Lines(), leases: leases);

        Assert.Equal("handed off, nothing pushed", outcome.Summary);
        Assert.Null(outcome.HeldUntil);
    }

    [Theory]
    [InlineData("handoff.md", 0)]
    [InlineData(null, 1)]
    public async Task AVoyageThatGotItsTurnAndPushedNothingIsStillADeadVoyage(string? file, int exit)
    {
        await Seed();
        var board = Board();

        for (var i = 0; i < 2; i++)
        {
            var leases = new BuildLeases(1);
            var gate = await leases.Acquire("gate-9", 1, BuildTurn.Gate, default, Ago(60));
            var outcome = await Run(new Acting(async _ =>
            {
                await CutRequest(leases, 50);
                var again = leases.Acquire(Builder, 9, BuildTurn.Lane, default, Ago(40));
                leases.Release(gate.Id, Ago(30));
                leases.Release((await again).Id, Ago(20));
            }, file: file, exit: exit), board, new Lines(), leases: leases);

            Assert.Null(outcome.HeldUntil);
        }

        Assert.All(board.Cards[1].Comments, c => Assert.Contains(Markers.Voyage, c.Body, StringComparison.Ordinal));
        Assert.Equal("two dead voyages — stalled", (await Run(new Asking("handoff.md", "never read"), board, new Lines())).Summary);
    }

    // A round that ends by its own file ends by it, whatever its turns were: with its PR open, and with no branch to open one from.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task APrsWordsWithNothingPushedAndNoTurnGrantedEndAsToday(bool open)
    {
        await Seed();
        if (open)
        {
            await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
            Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        }
        var board = Board();
        var leases = new BuildLeases(1);

        var outcome = await Run(new Acting(_ => NeverGranted(leases)), board, new Lines(), item: open ? Round(await RemoteHead(Story)) : null, leases: leases);

        Assert.True(outcome.Failed);
        Assert.Equal(open ? "PR #7 open, nothing pushed — dead" : "dead voyage (exit 0)", outcome.Summary);
        Assert.Null(outcome.HeldUntil);
        Assert.Contains(Markers.Voyage, board.Cards[1].Comments.Single().Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ruling.md", "Ruling")]
    [InlineData("done.md", "Reanalyze")]
    [InlineData("elsewhere.md", "Reanalyze")]
    [InlineData("hand.md", "Held")]
    public async Task AnEndingFileWithNoTurnGrantedEndsAsToday(string file, string evt)
    {
        await Seed();
        var board = Board();
        var leases = new BuildLeases(1);

        var outcome = await Run(new Acting(_ => NeverGranted(leases), file: file), board, new Lines(), leases: leases);

        Assert.Equal(evt, outcome.Event);
        Assert.Null(outcome.HeldUntil);
        Assert.DoesNotContain(board.Cards[1].Comments, c => c.Body.Contains("no build turn", StringComparison.Ordinal));
    }

    // What already counts no voyage is said as it is.
    [Fact]
    public async Task APrMovedUnderARoundWithNoTurnIsSaidAsAMovedHead()
    {
        await Seed();
        await Shell.Git(Remote, "update-ref", $"refs/heads/{Story}", "refs/heads/main");
        Repo.Open.Add(new PrRef(7, "a story", Story, null, "acme/app"));
        var board = Board();
        var leases = new BuildLeases(1);

        var outcome = await Run(new Acting(async _ =>
        {
            await NeverGranted(leases);
            await AnotherMachinePushes();
        }, file: "handoff.md"), board, new Lines(), item: Round(await RemoteHead(Story)), leases: leases);

        Assert.Contains("moved under the round", outcome.Summary, StringComparison.Ordinal);
        Assert.Null(outcome.HeldUntil);
        Assert.DoesNotContain("no build turn", board.Cards[1].Comments.Single().Body, StringComparison.Ordinal);
    }
}
