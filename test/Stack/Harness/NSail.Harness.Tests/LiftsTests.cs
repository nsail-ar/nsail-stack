// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using System.Text.Json;
using NSail.Harness.GitHub;

namespace NSail.Harness.Tests;

// Whose lift of a hold it was: the harness announces its own, and any other is a hand's, whichever
// login made it.
public class LiftsTests
{
    const string Login = "crew";
    static readonly DateTimeOffset At = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
    static readonly Markers Reader = new("reviewer", ["fleet"]);

    // A story's events and comments, as GitHub answers them.
    sealed class Story : HttpMessageHandler
    {
        readonly List<object> _events = [];
        readonly List<object> _comments = [];

        public Story Event(string kind, int second, string? by = Login, string label = Labels.Stalled)
        {
            _events.Add(new { @event = kind, label = new { name = label }, actor = by is null ? null : new { login = by }, created_at = At.AddSeconds(second) });
            return this;
        }

        public Story Says(string body, int second, string by = Login)
        {
            _comments.Add(new { id = _comments.Count + 1, body, user = new { login = by }, created_at = At.AddSeconds(second) });
            return this;
        }

        public Story Announces(int second, string label = Labels.Stalled, string by = Login)
        {
            return Says($"Claim.\n\n{Markers.Lifting(label)}", second, by);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var asked = request.RequestUri!.AbsolutePath.EndsWith("/events", StringComparison.Ordinal) ? _events : _comments;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(asked), Encoding.UTF8, "application/json") });
        }

        public GitHubBoard Board()
        {
            return new GitHubBoard(new GitHubClient(new HttpClient(this) { BaseAddress = new Uri("https://api.github.com/") }), "o/r", new GitHubBoardOptions { Repository = "o/r", Project = 1 });
        }

        // The second of the last lift by a hand; null with none.
        public async Task<int?> ByHand()
        {
            return (int?)(await Board().LastLift(1, Reader, Login) - At)?.TotalSeconds;
        }
    }

    [Theory]
    [InlineData(Login)]
    [InlineData("fleet")]
    public async Task AnAnnouncedRemovalIsPassedOverForTheHandsBeforeIt(string harness)
    {
        var story = new Story().Event("labeled", 0).Event("unlabeled", 10, "ana").Event("labeled", 20).Announces(30, by: harness).Event("unlabeled", 31, harness);

        Assert.Equal(10, await story.ByHand());
        Assert.Equal(At.AddSeconds(31), await story.Board().LastLiftByAnyone(1));
    }

    // GitHub dates both to the second.
    [Fact]
    public async Task AnAnnouncementInItsRemovalsOwnSecondStillAnnouncesIt()
    {
        Assert.Null(await new Story().Event("labeled", 0).Announces(30).Event("unlabeled", 30).ByHand());
    }

    // K1: with nothing said, whoever's login it was.
    [Theory]
    [InlineData(Login)]
    [InlineData("ana")]
    [InlineData(null)]
    public async Task ARemovalNobodyAnnouncedIsAHands(string? by)
    {
        Assert.Equal(30, await new Story().Event("labeled", 0).Event("unlabeled", 30, by).ByHand());
    }

    [Fact]
    public async Task OneAnnouncementHidesOneRemoval()
    {
        Assert.Equal(60, await new Story().Event("labeled", 0).Announces(30).Event("unlabeled", 31).Event("labeled", 50).Event("unlabeled", 60).ByHand());
    }

    // It took nothing off: the label was not worn, so the next event is somebody putting it on.
    [Fact]
    public async Task AnAnnouncementOfALabelNotWornHidesNoLaterLift()
    {
        Assert.Equal(60, await new Story().Announces(30).Event("labeled", 40).Event("unlabeled", 60).ByHand());
    }

    [Fact]
    public async Task AWithdrawnAnnouncementHidesNoLaterLift()
    {
        Assert.Equal(60, await new Story().Event("labeled", 0).Announces(30).Says($"x\n{Markers.LiftWithdrawn(Labels.Stalled)}", 32).Event("unlabeled", 60).ByHand());
    }

    // The removal's answer was lost, not the removal.
    [Fact]
    public async Task AWithdrawalAfterTheRemovalLeavesItTheHarnesss()
    {
        Assert.Null(await new Story().Event("labeled", 0).Announces(30).Event("unlabeled", 31).Says($"x\n{Markers.LiftWithdrawn(Labels.Stalled)}", 33).ByHand());
    }

    [Fact]
    public async Task AnAnnouncementHidesNeitherAnotherLoginsLiftNorAnotherLabelsNorOnePastItsWindow()
    {
        var late = 30 + (int)Lifts.Window.TotalSeconds + 1;

        Assert.Equal(31, await new Story().Event("labeled", 0).Announces(30).Event("unlabeled", 31, "ana").ByHand());
        Assert.Equal(31, await new Story().Event("labeled", 0, label: Labels.Ruling).Announces(30).Event("unlabeled", 31, label: Labels.Ruling).ByHand());
        Assert.Equal(late, await new Story().Event("labeled", 0).Announces(30).Event("unlabeled", late).ByHand());
    }

    [Fact]
    public async Task AnAnnouncementAnyoneElseWroteIsNone()
    {
        Assert.Equal(31, await new Story().Event("labeled", 0).Announces(30, by: "ana").Event("unlabeled", 31).ByHand());
    }

    // AC4: the tests' board tells the last lift from the labels taken off in the test and by whom.
    [Fact]
    public async Task TheTestsBoardDerivesTheLastLiftFromWhatWasTakenOffAndByWhom()
    {
        var board = new MemoryBoard();
        board.Add(1);
        Assert.Null(await board.LastLift(1, Reader, "harness"));

        await board.RemoveLabel(1, Labels.Stalled);
        Assert.Null(await board.LastLiftByAnyone(1));

        await board.Lift(1, Labels.Stalled, own: true);
        Assert.Null(await board.LastLift(1, Reader, "harness"));
        var own = await board.LastLiftByAnyone(1);
        Assert.NotNull(own);

        await board.AddLabels(1, Labels.Ruling, Labels.P1);
        board.Actor = "ana";
        await board.RemoveLabel(1, Labels.P1);
        Assert.Null(await board.LastLift(1, Reader, "harness"));
        await board.RemoveLabel(1, Labels.Ruling);
        Assert.True(await board.LastLift(1, Reader, "harness") > own);
    }

    // The removal the board refused leaves the label on, and the lift that follows is a hand's, on the harness's login too.
    [Fact]
    public async Task ALiftTheBoardRefusedIsWithdrawnAndTheNextIsAHands()
    {
        var board = new MemoryBoard();
        board.Add(1);
        await board.AddLabels(1, Labels.Stalled);
        board.NextRemoveLabelThrows = new ProviderException("the board refused the removal", 502);

        await Assert.ThrowsAsync<ProviderException>(() => Lifts.TakeOff(board, 1, Labels.Stalled, new HashSet<string>(), "Ready", new HarnessTexts()));

        Assert.Contains(Labels.Stalled, board.Cards[1].Labels);
        Assert.Contains(Markers.LiftWithdrawn(Labels.Stalled), board.Cards[1].Comments[^1].Body);
        await board.RemoveLabel(1, Labels.Stalled);
        Assert.NotNull(await board.LastLift(1, Reader, "harness"));
    }

    [Fact]
    public async Task AHoldTheStoryDoesNotWearIsNeitherAnnouncedNorTakenOff()
    {
        var board = new MemoryBoard();
        board.Add(1);

        await Lifts.TakeOff(board, 1, Labels.Stalled, new HashSet<string>(), "Clean", new HarnessTexts());

        Assert.Empty(board.Cards[1].Comments);
    }

    // A seat's words announce nothing.
    [Fact]
    public void ASeatsWordsCarryNoLiftMarker()
    {
        Assert.DoesNotContain("harness:lift", Markers.StripStory($"Done.\n{Markers.Lifting(Labels.Ruling)}\n{Markers.LiftWithdrawn(Labels.Ruling)}\n{Markers.LiftOnly}"));
    }
}
