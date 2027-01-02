// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.Logging;
using NSail.Harness.Agents;

namespace NSail.Harness.Tests;

// A board kept in memory, for the jobs that only talk to the board.
sealed class MemoryBoard : IBoard
{
    public sealed class Card
    {
        public string Title = "";
        public string Body = "";
        public string Author = "";
        public string Stage = "";
        public HashSet<string> Labels = [];
        public DateTimeOffset? ClosedAt;
        public DateTimeOffset? TouchedAt;
        public bool Muted;
        public List<StoryComment> Comments = [];
        public List<int> Blockers = [];
        public List<int> OpenBlockers = [];
        public List<int> Children = [];
        public int? Milestone;
    }

    public Dictionary<int, Card> Cards { get; } = [];
    int _next = 100;

    public string Name => "memory";

    public Card Add(int n, string title = "a story", string body = "", string stage = "Ready", DateTimeOffset? closedAt = null, bool muted = false, params string[] labels)
    {
        var card = new Card { Title = title, Body = body, Stage = stage, ClosedAt = closedAt, Muted = muted, Labels = [.. labels] };
        Cards[n] = card;
        return card;
    }

    // How many times the whole board, and a story's labels, were read.
    public int StoriesReads { get; private set; }

    public int LabelReads { get; private set; }

    public Task<IReadOnlyList<Issue>> Stories(CancellationToken ct = default)
    {
        StoriesReads++;
        IReadOnlyList<Issue> open = Cards.Where(c => c.Value.ClosedAt is null)
            .Select(c => new Issue(c.Key, c.Value.Title, c.Value.Labels.ToHashSet(), c.Value.Stage, c.Value.Children.Count, c.Value.OpenBlockers.ToList(), -1, c.Value.Milestone is not null,
                Cards.Where(p => p.Value.Children.Contains(c.Key)).Select(p => p.Key).FirstOrDefault(), 0)
            {
                TouchedAt = c.Value.TouchedAt,
                Milestone = Worn(c.Value),
                ParentMilestone = Cards.Where(p => p.Value.Children.Contains(c.Key)).Select(p => Worn(p.Value)).FirstOrDefault(),
                OpenSubIssues = c.Value.Children.Count(k => !Cards.TryGetValue(k, out var child) || child.ClosedAt is null),
            }).ToList();
        return Task.FromResult(open);
    }

    public Task<StoryText> Story(int story, CancellationToken ct = default)
    {
        if (!Cards.TryGetValue(story, out var c)) throw new ProviderException($"no story {story}", 404);
        return Task.FromResult(new StoryText(c.Title, c.Body, c.ClosedAt is null));
    }

    // When set, a story's stage is read through it: another board's read, as GitHub answers it.
    public Func<int, CancellationToken, Task<string>>? StageRead { get; set; }

    public Task<string> StageOf(int story, CancellationToken ct = default)
    {
        return StageRead is { } read ? read(story, ct) : Task.FromResult(Cards[story].Stage);
    }

    // A provider's refusal thrown by the next SetStage or Close, once.
    public Exception? NextSetStageThrows { get; set; }

    public Exception? NextCloseThrows { get; set; }

    public Task SetStage(int story, string stage, CancellationToken ct = default)
    {
        var refused = NextSetStageThrows;
        NextSetStageThrows = null;
        if (refused is not null) throw refused;
        Cards[story].Stage = stage;
        return Task.CompletedTask;
    }

    public bool FailStageWrites { get; set; }

    public Task<bool> TrySetStage(int story, string stage, ILogger log, CancellationToken ct = default)
    {
        if (FailStageWrites) return Task.FromResult(false);
        Cards[story].Stage = stage;
        return Task.FromResult(true);
    }

    // The board does not answer a label read, as when the network is down.
    public bool LabelsDown { get; set; }

    // The next label read answers these, once, as a read taken before another harness's write.
    public IReadOnlySet<string>? NextLabels { get; set; }

    public Task<IReadOnlySet<string>> Labels(int story, CancellationToken ct = default)
    {
        LabelReads++;
        if (LabelsDown) throw new HttpRequestException("the board is down");
        if (NextLabels is { } stale)
        {
            NextLabels = null;
            return Task.FromResult(stale);
        }
        return Task.FromResult<IReadOnlySet<string>>(Cards[story].Labels.ToHashSet());
    }

    // A provider's refusal thrown by the next AddLabels, once.
    public Exception? NextAddLabelsThrows { get; set; }

    public Task AddLabels(int story, params string[] labels)
    {
        var refused = NextAddLabelsThrows;
        NextAddLabelsThrows = null;
        if (refused is not null) throw refused;
        foreach (var label in labels)
        {
            if (Cards[story].Labels.Add(label))
            {
                Labeled[(story, label)] = Record(story, label, on: true);
            }
        }
        return Task.CompletedTask;
    }

    public Task RemoveLabel(int story, string label)
    {
        var refused = NextRemoveLabelThrows;
        NextRemoveLabelThrows = null;
        if (refused is not null) throw refused;
        if (RemovalsRefused > 0)
        {
            RemovalsRefused--;
            throw new ProviderException("the board refused the removal", 502);
        }
        if (Cards[story].Labels.Remove(label)) Record(story, label, on: false);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<string>> KnownLabels(CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<string>>(Cards.Values.SelectMany(c => c.Labels).Distinct().ToList());
    }

    public Task<IReadOnlyDictionary<string, DateTimeOffset>> LabeledAt(int story, IReadOnlyCollection<string> labels, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyDictionary<string, DateTimeOffset>>(Labeled.Where(p => p.Key.Story == story && labels.Contains(p.Key.Label)).ToDictionary(p => p.Key.Label, p => p.Value));
    }

    public Dictionary<(int Story, string Label), DateTimeOffset> Labeled { get; } = [];

    // Whose login writes: the harness's own, unless a test acts as a person.
    public string Actor { get; set; } = "harness";

    // When the board dates what is written, for what a test does in the past; null, now.
    public DateTimeOffset? Clock { get; set; }

    // Who put on and took off each label and when, written by the act alone, as the provider's events are.
    readonly List<(int Story, LabelEvent Event)> _events = [];
    DateTimeOffset _last;

    // No two writes of the present share an instant, so what came first is told by its date.
    DateTimeOffset Now()
    {
        if (Clock is { } at) return at;
        var now = DateTimeOffset.UtcNow;
        return _last = now > _last ? now : _last.AddTicks(1);
    }

    DateTimeOffset Record(int story, string label, bool on)
    {
        var at = Now();
        _events.Add((story, new LabelEvent(label, on, Actor, at)));
        return at;
    }

    public Task<IReadOnlyList<LabelEvent>> LabelEvents(int story, IReadOnlyCollection<string> labels, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<LabelEvent>>([.. _events.Where(e => e.Story == story && labels.Contains(e.Event.Label)).Select(e => e.Event).OrderBy(e => e.At)]);
    }

    // A hold put on and taken off again: by `by`, at `at`, said first by the harness when it is its own rules' (`own`).
    public async Task Lift(int story, string label, DateTimeOffset? at = null, string by = "harness", bool own = false)
    {
        var (actor, clock) = (Actor, Clock);
        (Actor, Clock) = (by, at?.AddSeconds(-1));
        if (!Cards[story].Labels.Contains(label)) await AddLabels(story, label);
        Clock = at;
        if (own) await NSail.Harness.Lifts.TakeOff(this, story, label, new HashSet<string>(), "a test", new HarnessTexts());
        else await RemoveLabel(story, label);
        (Actor, Clock) = (actor, clock);
    }

    // The next label removal is refused, once.
    public Exception? NextRemoveLabelThrows { get; set; }

    // How many of the next label removals the board refuses.
    public int RemovalsRefused { get; set; }

    // A provider's refusal thrown by the next Comment, once.
    public Exception? NextCommentThrows { get; set; }

    // How many more comments the board takes before it refuses one.
    public int? CommentsLeft { get; set; }

    public Task Comment(int story, string body)
    {
        if (CommentsLeft is { } left)
        {
            if (left == 0) throw new ProviderException("the board refused the comment", 502);
            CommentsLeft = left - 1;
        }
        var refused = NextCommentThrows;
        NextCommentThrows = null;
        if (refused is not null) throw refused;
        Cards[story].Comments.Add(new StoryComment(Now(), body, Actor, Cards[story].Comments.Count + 1));
        return Task.CompletedTask;
    }

    // The stories whose thread was read, in order.
    public List<int> ThreadReads { get; } = [];

    // The stories whose thread does not read.
    public HashSet<int> Unreadable { get; } = [];

    public Task<IReadOnlyList<StoryComment>> Comments(int story, CancellationToken ct = default)
    {
        ThreadReads.Add(story);
        if (Unreadable.Contains(story)) throw new ProviderException("the thread did not read", 502);
        return Task.FromResult<IReadOnlyList<StoryComment>>(Cards.TryGetValue(story, out var card) ? card.Comments.ToList() : []);
    }

    public Task Amend(int story, StoryComment comment, string body, CancellationToken ct = default)
    {
        var at = Cards[story].Comments.FindIndex(c => c == comment);
        Cards[story].Comments[at] = Cards[story].Comments[at] with { Body = body };
        return Task.CompletedTask;
    }

    public Task UpdateBody(int story, string body, CancellationToken ct = default)
    {
        Cards[story].Body = body;
        return Task.CompletedTask;
    }

    public Task Reopen(int story, CancellationToken ct = default)
    {
        Cards[story].ClosedAt = null;
        return Task.CompletedTask;
    }

    public Task Close(int story, CancellationToken ct = default)
    {
        var refused = NextCloseThrows;
        NextCloseThrows = null;
        if (refused is not null) throw refused;
        Cards[story].ClosedAt = DateTimeOffset.UtcNow;
        return Task.CompletedTask;
    }

    // How many more stories the board files before it refuses one, as when the network drops midway.
    public int? CreatesLeft { get; set; }

    public Task<int> CreateStory(string title, string body, IReadOnlyCollection<string> labels, CancellationToken ct = default)
    {
        if (CreatesLeft is { } left)
        {
            if (left == 0) throw new ProviderException("the board refused the story", 502);
            CreatesLeft = left - 1;
        }
        var n = _next++;
        Add(n, title, body, stage: "", labels: [.. labels]).Author = "harness";
        return Task.FromResult(n);
    }

    public Task<int?> FindOpen(string title, IReadOnlyCollection<string> labels, bool exact = true, CancellationToken ct = default)
    {
        return Task.FromResult(Cards.Where(c => c.Value.ClosedAt is null && (exact ? c.Value.Title == title : c.Value.Title.StartsWith(title, StringComparison.Ordinal)) && labels.All(l => c.Value.Labels.Contains(l))).Select(c => (int?)c.Key).FirstOrDefault());
    }

    // A provider's refusal thrown by every OpenTitled.
    public Exception? OpenTitledThrows { get; set; }

    public Task<IReadOnlyList<OpenStory>> OpenTitled(string prefix, CancellationToken ct = default)
    {
        if (OpenTitledThrows is not null) throw OpenTitledThrows;
        return Task.FromResult<IReadOnlyList<OpenStory>>(Cards.Where(c => c.Value.ClosedAt is null && c.Value.Title.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(c => c.Key)
            .Select(c => new OpenStory(c.Key, c.Value.Title, c.Value.Author, c.Value.Labels.ToHashSet())).ToList());
    }

    // A provider's refusal thrown by every Attach; without one the board keeps no attachments.
    public Exception? AttachThrows { get; init; }

    public Task<Uri?> Attach(int story, string name, Stream content, string contentType, CancellationToken ct = default)
    {
        return AttachThrows is null ? Task.FromResult<Uri?>(null) : throw AttachThrows;
    }

    // What the closed sweep reads: the stories closed of late, each with the column it stands in.
    public List<(int Number, string Stage)> ClosedLately { get; } = [];

    public Task<IReadOnlyList<(int Number, string Stage)>> ClosedSince(DateTimeOffset since, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<(int, string)>>([.. ClosedLately]);
    }

    public Task<int> Children(int story, CancellationToken ct = default)
    {
        return Task.FromResult(Cards[story].Children.Count);
    }

    public Exception? NextAddChildThrows { get; set; }

    public Task AddChild(int story, int child, CancellationToken ct = default)
    {
        var refused = NextAddChildThrows;
        NextAddChildThrows = null;
        if (refused is not null) throw refused;
        Cards[story].Children.Add(child);
        return Task.CompletedTask;
    }

    public Exception? NextRemoveChildThrows { get; set; }

    public Task RemoveChild(int story, int child, CancellationToken ct = default)
    {
        var refused = NextRemoveChildThrows;
        NextRemoveChildThrows = null;
        if (refused is not null) throw refused;
        Cards[story].Children.Remove(child);
        return Task.CompletedTask;
    }

    public Task<FamilyStory?> Parent(int story, CancellationToken ct = default)
    {
        AskedAbove.Add(story);
        return Task.FromResult(Cards.Where(c => c.Value.Children.Contains(story)).Select(c => new FamilyStory(c.Key, c.Value.Title, c.Value.ClosedAt is null) { Milestone = Worn(c.Value) }).FirstOrDefault());
    }

    public Task<IReadOnlyList<FamilyStory>> SubIssues(int story, CancellationToken ct = default)
    {
        Asked.Add(story);
        return Task.FromResult<IReadOnlyList<FamilyStory>>(Cards[story].Children.Select(c => new FamilyStory(c, Cards[c].Title, Cards[c].ClosedAt is null) { SubIssues = Cards[c].Children.Count, Milestone = Worn(Cards[c]) }).ToList());
    }

    // The stories whose sub-issues were asked for, and those whose parent was, in order.
    public List<int> Asked { get; } = [];

    public List<int> AskedAbove { get; } = [];

    // The versions the board holds, by name.
    public HashSet<string> Versions { get; } = [];

    public Task<bool> HasVersion(string version, CancellationToken ct = default)
    {
        return Task.FromResult(Versions.Contains(version) || Plans.Values.Any(m => m.Title == version));
    }

    // The board's milestones, by number.
    public Dictionary<int, Milestone> Plans { get; } = [];

    public Milestone Plan(string title, bool open = true, DateTimeOffset? due = null)
    {
        var milestone = new Milestone(Plans.Count + 1, title, open, due);
        Plans[milestone.Number] = milestone;
        return milestone;
    }

    // The milestone titled so, opened where the board holds none.
    public Milestone Titled(string title)
    {
        return Plans.Values.FirstOrDefault(m => m.Title == title) ?? Plan(title);
    }

    // The milestone a card wears, with how many issues wear it.
    Milestone? Worn(Card card)
    {
        return card.Milestone is { } n ? Plans[n] with { Issues = Cards.Values.Count(c => c.Milestone == n) } : null;
    }

    // How many times the open milestones were asked for, and the milestones whose issues were.
    public int MilestonesAsked { get; private set; }

    public List<int> WearingAsked { get; } = [];

    public Task<IReadOnlyList<Milestone>> Milestones(CancellationToken ct = default)
    {
        MilestonesAsked++;
        return Task.FromResult<IReadOnlyList<Milestone>>(Plans.Values.Where(m => m.Open).OrderBy(m => m.Number).Select(m => m with { Issues = Cards.Values.Count(c => c.Milestone == m.Number) }).ToList());
    }

    // What happens on the board right before a story's milestone is asked for.
    public Action<int>? MilestoneAsked { get; set; }

    public Task<Milestone?> MilestoneOf(int story, CancellationToken ct = default)
    {
        MilestoneAsked?.Invoke(story);
        return Task.FromResult(Worn(Cards[story]));
    }

    // A provider's refusal thrown by the next SetMilestone.
    public Exception? NextSetMilestoneThrows { get; set; }

    public Task SetMilestone(int story, int? milestone, CancellationToken ct = default)
    {
        var refused = NextSetMilestoneThrows;
        NextSetMilestoneThrows = null;
        if (refused is not null) throw refused;
        if (milestone is { } n && !Plans.ContainsKey(n)) throw new ProviderException($"no milestone {n}", 422);
        Cards[story].Milestone = milestone;
        return Task.CompletedTask;
    }

    // How many closes of a milestone the board refuses before it takes one.
    public int RefusedCloses { get; set; }

    public Task CloseMilestone(int milestone, CancellationToken ct = default)
    {
        if (RefusedCloses-- > 0) throw new ProviderException("the board refused the close", 502);
        Plans[milestone] = Plans[milestone] with { Open = false };
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FamilyStory>> Wearing(int milestone, string? label = null, CancellationToken ct = default)
    {
        WearingAsked.Add(milestone);
        return Task.FromResult<IReadOnlyList<FamilyStory>>(Cards.Where(c => c.Value.Milestone == milestone && (label is null || c.Value.Labels.Contains(label))).OrderBy(c => c.Key)
            .Select(c => new FamilyStory(c.Key, c.Value.Title, c.Value.ClosedAt is null) { SubIssues = c.Value.Children.Count, Milestone = Worn(c.Value) }).ToList());
    }

    public async Task<int> CreateStory(string title, string body, IReadOnlyCollection<string> labels, int milestone, CancellationToken ct = default)
    {
        var n = await CreateStory(title, body, labels, ct);
        Cards[n].Milestone = milestone;
        return n;
    }

    // The versions asked for by name, in order.
    public List<string> VersionsAsked { get; } = [];

    public Task<bool> VersionClosed(string version, CancellationToken ct = default)
    {
        VersionsAsked.Add(version);
        return Task.FromResult(Plans.Values.Any(m => m.Title == version && !m.Open));
    }

    public Task<Milestone?> Version(string version, CancellationToken ct = default)
    {
        VersionsAsked.Add(version);
        return Task.FromResult<Milestone?>(Plans.Values.FirstOrDefault(m => m.Title == version));
    }

    public Task SetVersion(int story, string version, CancellationToken ct = default)
    {
        Cards[story].Milestone = Titled(version).Number;
        return Task.CompletedTask;
    }

    public Task CloseVersion(string version, CancellationToken ct = default)
    {
        return CloseMilestone(Titled(version).Number, ct);
    }

    // The versions closed.
    public IEnumerable<string> ClosedVersions => Plans.Values.Where(m => !m.Open).Select(m => m.Title);

    public Task<IReadOnlyList<FiledStory>> Labelled(string label, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<FiledStory>>(Cards.Where(c => c.Value.Labels.Contains(label))
            .Select(c => new FiledStory(c.Key, c.Value.Title, c.Value.Body, c.Value.ClosedAt, c.Value.Muted) { Milestone = Worn(c.Value) }).ToList());
    }

    public Task<IReadOnlyList<int>> BlockedBy(int story, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<int>>(Cards[story].Blockers.ToList());
    }

    public Task Block(int story, int blocker, CancellationToken ct = default)
    {
        if (!Cards.ContainsKey(blocker)) throw new ProviderException($"no story {blocker}", 404);
        Cards[story].Blockers.Add(blocker);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<OpenStory>> OpenSaying(string phrase, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<OpenStory>>(Cards.Where(c => c.Value.ClosedAt is null && c.Value.Comments.Any(k => k.Body.Contains(phrase, StringComparison.Ordinal))).OrderBy(c => c.Key)
            .Select(c => new OpenStory(c.Key, c.Value.Title, c.Value.Author, c.Value.Labels.ToHashSet())).ToList());
    }
}

// An agent no test runs.
sealed class NoAgent : IAgent
{
    public string Driver => "none";

    public Task<AgentResult> Run(AgentRun run, CancellationToken ct)
    {
        throw new NotSupportedException();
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
