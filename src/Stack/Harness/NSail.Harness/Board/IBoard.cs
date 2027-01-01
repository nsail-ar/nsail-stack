// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Board;

// Where the stories live: what each one says, where it stands, what holds it and what was said about
// it. The harness is the only one that talks to it; a seat reads the story the harness lays down.
// Stage names are the pipeline's own (Stages); a board that calls them otherwise maps them.
public interface IBoard
{
    string Name { get; }

    // Every open story, as the planner reads them.
    Task<IReadOnlyList<Issue>> Stories(CancellationToken ct = default);

    Task<StoryText> Story(int story, CancellationToken ct = default);

    Task<string> StageOf(int story, CancellationToken ct = default);

    Task SetStage(int story, string stage, CancellationToken ct = default);

    // A stage move that may fail without failing the job: it says so in the log and returns false.
    Task<bool> TrySetStage(int story, string stage, ILogger log, CancellationToken ct = default);

    Task<IReadOnlySet<string>> Labels(int story, CancellationToken ct = default);

    Task AddLabels(int story, params string[] labels);

    // Removing a label the story does not carry is not an error.
    Task RemoveLabel(int story, string label);

    // Every label the board knows, whether or not a story wears it.
    Task<IReadOnlyList<string>> KnownLabels(CancellationToken ct = default);

    // A label the board lacks, made known to it; one it holds by then (another harness made it) is left as
    // it is, and is no error. A board that cannot throws, and the start says which labels it lacks.
    Task CreateLabel(string label, CancellationToken ct = default)
    {
        throw new NotSupportedException($"the board {Name} creates no labels");
    }

    // When each of these labels was last put on the story; one never put on it is absent.
    Task<IReadOnlyDictionary<string, DateTimeOffset>> LabeledAt(int story, IReadOnlyCollection<string> labels, CancellationToken ct = default);

    // Every time one of these labels was put on the story or taken off it, and by whom, oldest first: a
    // hand's lift is told from the harness's by them (Lifts).
    Task<IReadOnlyList<LabelEvent>> LabelEvents(int story, IReadOnlyCollection<string> labels, CancellationToken ct = default);

    Task Comment(int story, string body);

    Task<IReadOnlyList<StoryComment>> Comments(int story, CancellationToken ct = default);

    // A comment of the story said again with another body, in its place and at its time; a board that edits no
    // comment leaves it as it is.
    Task Amend(int story, StoryComment comment, string body, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    Task UpdateBody(int story, string body, CancellationToken ct = default);

    Task Close(int story, CancellationToken ct = default);

    // A closed story open again (one whose change is reverted, to be built again); a board that keeps
    // no open state has nothing to do.
    Task Reopen(int story, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    // A file uploaded where a comment on the story can show it (an image inline, a video as a
    // player): its address, or null on a board that keeps no attachments.
    Task<Uri?> Attach(int story, string name, Stream content, string contentType, CancellationToken ct = default)
    {
        return Task.FromResult<Uri?>(null);
    }

    // Where a person opens the story; null on a board with no page for it.
    Uri? Link(int story)
    {
        return null;
    }

    // The labels travel in the create call: a cut after it leaves a story the next pass can find.
    Task<int> CreateStory(string title, string body, IReadOnlyCollection<string> labels, CancellationToken ct = default);

    // The same, the story wearing the milestone from its first moment where the board can file it so.
    async Task<int> CreateStory(string title, string body, IReadOnlyCollection<string> labels, int milestone, CancellationToken ct = default)
    {
        var story = await CreateStory(title, body, labels, ct);
        await SetMilestone(story, milestone, ct);
        return story;
    }

    // The open story titled exactly so (exact) or whose title starts so (the oldest), if any, narrowed to those carrying
    // all of labels when given; a consistent read, never a lagging index. Identity is the title: labels are edited by hand.
    Task<int?> FindOpen(string title, IReadOnlyCollection<string> labels, bool exact = true, CancellationToken ct = default);

    // Every open story whose title starts so, oldest first, with who filed it and its labels: a consistent
    // read, never a lagging index. Where the title alone is not identity, the filer is.
    Task<IReadOnlyList<OpenStory>> OpenTitled(string prefix, CancellationToken ct = default);

    // The stories closed since this instant, with the stage each one stands in: one closed outside
    // the harness (a hand, a script) keeps whatever column it had until something moves it.
    Task<IReadOnlyList<(int Number, string Stage)>> ClosedSince(DateTimeOffset since, CancellationToken ct = default);

    // How many stories hang under this one: an epic is built through its children.
    Task<int> Children(int story, CancellationToken ct = default);

    // Hangs the child under the story, where the board keeps such a tree.
    Task AddChild(int story, int child, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    // Takes the child off the story it hangs under.
    Task RemoveChild(int story, int child, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    // The story this one hangs under; null with none, or on a board that keeps no such tree.
    Task<FamilyStory?> Parent(int story, CancellationToken ct = default)
    {
        return Task.FromResult<FamilyStory?>(null);
    }

    // The stories that hang under this one, open or closed, in the board's order.
    Task<IReadOnlyList<FamilyStory>> SubIssues(int story, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<FamilyStory>>([]);
    }

    // The versions a release ships (on GitHub, a milestone named as its tag). A board that keeps
    // none answers that no version is closed and ignores the rest.
    // Closed: the version was shipped, its stories walked.
    Task<bool> VersionClosed(string version, CancellationToken ct = default)
    {
        return Task.FromResult(false);
    }

    // The version of this name as the board's milestone, open or closed; null where it holds none.
    Task<Milestone?> Version(string version, CancellationToken ct = default)
    {
        return Task.FromResult<Milestone?>(null);
    }

    // Whether the board holds a version of this name, shipped or not: its number is taken for good.
    Task<bool> HasVersion(string version, CancellationToken ct = default)
    {
        return Task.FromResult(false);
    }

    // The story ships in the version, which is opened if the board does not name it yet.
    Task SetVersion(int story, string version, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    Task CloseVersion(string version, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    // The milestones people plan with, by their number on the board (Milestone). A board that keeps none
    // answers none and ignores the rest: the harness opens no milestone here and removes none.
    // The open ones.
    Task<IReadOnlyList<Milestone>> Milestones(CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<Milestone>>([]);
    }

    // The milestone the story wears, open or closed as the story may be; null with none.
    Task<Milestone?> MilestoneOf(int story, CancellationToken ct = default)
    {
        return Task.FromResult<Milestone?>(null);
    }

    // The story wears the milestone; null takes off the one it wears.
    Task SetMilestone(int story, int? milestone, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    Task CloseMilestone(int milestone, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    // Every issue that wears the milestone, open or closed, narrowed to those carrying the label when one
    // is given: a consistent read, never a lagging index.
    Task<IReadOnlyList<FamilyStory>> Wearing(int milestone, string? label = null, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<FamilyStory>>([]);
    }

    // Every story wearing the label, open or closed, with its body: how a watcher finds the story it
    // already filed. A board that cannot list them answers none, and the watcher files again.
    Task<IReadOnlyList<FiledStory>> Labelled(string label, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<FiledStory>>([]);
    }

    // The stories the board links as blocking this one, open or closed.
    Task<IReadOnlyList<int>> BlockedBy(int story, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<int>>([]);
    }

    // Links the blocker as blocking the story, where the board keeps such links.
    Task Block(int story, int blocker, CancellationToken ct = default)
    {
        return Task.CompletedTask;
    }

    // Every open story with a comment that says the phrase, from the provider's search: an index that
    // may lag a minute behind. A board that cannot search answers none.
    Task<IReadOnlyList<OpenStory>> OpenSaying(string phrase, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<OpenStory>>([]);
    }
}
