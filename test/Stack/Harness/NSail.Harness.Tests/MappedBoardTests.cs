// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging;

namespace NSail.Harness.Tests;

public class MappedBoardTests
{
    // One story on a board that names things its own way.
    sealed class TeamBoard : IBoard
    {
        public List<LabelEvent> Dated { get; } = [];

        public HashSet<string> Worn { get; } = ["component/sales", "On fire", "bug"];
        public string Column { get; set; } = "Doing";

        public string Name => "team";

        public Task<IReadOnlyList<Issue>> Stories(CancellationToken ct = default)
        {
            IReadOnlyList<Issue> stories = [new Issue(1, "a story", Worn.ToHashSet(), Column, 0, [], -1, false, 0, 0)];
            return Task.FromResult(stories);
        }

        public Task<string> StageOf(int story, CancellationToken ct = default)
        {
            return Task.FromResult(Column);
        }

        public Task SetStage(int story, string stage, CancellationToken ct = default)
        {
            Column = stage;
            return Task.CompletedTask;
        }

        public Task<bool> TrySetStage(int story, string stage, ILogger log, CancellationToken ct = default)
        {
            Column = stage;
            return Task.FromResult(true);
        }

        public Task<IReadOnlySet<string>> Labels(int story, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlySet<string>>(Worn.ToHashSet());
        }

        public Task AddLabels(int story, params string[] labels)
        {
            Worn.UnionWith(labels);
            return Task.CompletedTask;
        }

        public Task RemoveLabel(int story, string label)
        {
            Worn.Remove(label);
            return Task.CompletedTask;
        }

        public Task<StoryText> Story(int story, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public List<string> Known { get; } = ["on fire", "component/sales"];

        public Task<IReadOnlyList<string>> KnownLabels(CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<string>>(Known);
        }

        public Task CreateLabel(string label, CancellationToken ct = default)
        {
            Known.Add(label);
            return Task.CompletedTask;
        }

        public Task<IReadOnlyDictionary<string, DateTimeOffset>> LabeledAt(int story, IReadOnlyCollection<string> labels, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<LabelEvent>> LabelEvents(int story, IReadOnlyCollection<string> labels, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<LabelEvent>>([.. Dated.Where(e => labels.Contains(e.Label))]);
        }

        public Task Comment(int story, string body)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<StoryComment>> Comments(int story, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task UpdateBody(int story, string body, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task Close(int story, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<int> CreateStory(string title, string body, IReadOnlyCollection<string> labels, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<int?> FindOpen(string title, IReadOnlyCollection<string> labels, bool exact = true, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<OpenStory>> OpenTitled(string prefix, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<OpenStory>>([new OpenStory(1, "a story", "harness", Worn.ToHashSet())]);
        }

        public Task<int> Children(int story, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<IReadOnlyList<(int Number, string Stage)>> ClosedSince(DateTimeOffset since, CancellationToken ct = default)
        {
            throw new NotSupportedException();
        }

        public Task<bool> HasVersion(string version, CancellationToken ct = default)
        {
            return Task.FromResult(version == "web/v1.2.0");
        }

        public Task<FamilyStory?> Parent(int story, CancellationToken ct = default)
        {
            return Task.FromResult<FamilyStory?>(new FamilyStory(9, "the epic", true));
        }

        public Task<IReadOnlyList<FamilyStory>> SubIssues(int story, CancellationToken ct = default)
        {
            return Task.FromResult<IReadOnlyList<FamilyStory>>([new FamilyStory(2, "a part", false)]);
        }
    }

    static readonly Dictionary<string, string> Columns = new() { [Stages.InProgress] = "Doing", [Stages.Ready] = "To do" };
    static readonly Dictionary<string, string> Tags = new() { [NSail.Harness.Labels.P1] = "On fire", ["area:"] = "component/" };

    [Fact]
    public async Task TheHarnessReadsItsOwnNames()
    {
        var board = new MappedBoard(new TeamBoard(), Columns, Tags);

        var story = (await board.Stories()).Single();

        Assert.Equal(Stages.InProgress, story.Stage);
        Assert.True(story.Has(NSail.Harness.Labels.P1));
        Assert.True(story.Has("area:sales"));
        Assert.True(story.Has("bug"));
    }

    [Fact]
    public async Task AStoryFoundByTitleWearsTheHarnessesLabels()
    {
        var board = new MappedBoard(new TeamBoard(), Columns, Tags);

        var story = Assert.Single(await board.OpenTitled("a "));

        Assert.Equal("harness", story.Author);
        Assert.Contains("area:sales", story.Labels);
        Assert.Contains(NSail.Harness.Labels.P1, story.Labels);
    }

    // A version's name is the release's tag on every board: it is asked as it is.
    [Fact]
    public async Task AVersionIsAskedOfTheBoardItMaps()
    {
        var board = new MappedBoard(new TeamBoard(), Columns, Tags);

        Assert.True(await board.HasVersion("web/v1.2.0"));
        Assert.False(await board.HasVersion("web/v1.2.1"));
    }

    [Fact]
    public async Task AStorysParentAndSubIssuesAreAskedOfTheBoardItMaps()
    {
        var board = new MappedBoard(new TeamBoard(), Columns, Tags);

        Assert.Equal(new FamilyStory(9, "the epic", true), await board.Parent(1));
        Assert.Equal([new FamilyStory(2, "a part", false)], await board.SubIssues(1));
    }

    [Fact]
    public async Task ALabelIsKnownInAnyCaseOfItsMappedNameAndCreatedByIt()
    {
        var team = new TeamBoard();
        var board = new MappedBoard(team, Columns, new Dictionary<string, string>(Tags) { [NSail.Harness.Labels.Screened] = "Behind a screen" });

        await board.CreateLabel(NSail.Harness.Labels.Screened);

        Assert.Equal([NSail.Harness.Labels.P1, "area:sales", NSail.Harness.Labels.Screened], await board.KnownLabels());
        Assert.Equal("Behind a screen", team.Known[^1]);
    }

    [Fact]
    public async Task WhatTheHarnessWritesLandsInTheBoardsNames()
    {
        var team = new TeamBoard();
        var board = new MappedBoard(team, Columns, Tags);

        await board.SetStage(1, Stages.Ready);
        await board.RemoveLabel(1, NSail.Harness.Labels.P1);
        await board.AddLabels(1, "area:stock", NSail.Harness.Labels.Stalled);

        Assert.Equal("To do", team.Column);
        Assert.DoesNotContain("On fire", team.Worn);
        Assert.Contains("component/stock", team.Worn);
        Assert.Contains("stalled", team.Worn);
    }

    // A hold the board calls otherwise comes back by the harness's name, which its lift's marker carries.
    [Fact]
    public async Task ALabelsEventsAreAskedByTheBoardsNameAndAnsweredByTheHarnesss()
    {
        var team = new TeamBoard();
        team.Dated.Add(new LabelEvent("On fire", false, "ana", DateTimeOffset.UnixEpoch));
        var mapped = new MappedBoard(team, new Dictionary<string, string>(), new Dictionary<string, string> { [Labels.Stalled] = "On fire" });

        Assert.Equal([new LabelEvent(Labels.Stalled, false, "ana", DateTimeOffset.UnixEpoch)], await mapped.LabelEvents(1, Labels.Lifts));
    }
}
