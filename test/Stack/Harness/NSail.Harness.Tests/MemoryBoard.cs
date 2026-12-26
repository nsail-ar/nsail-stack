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
        public bool Muted;
        public List<StoryComment> Comments = [];
        public List<int> Blockers = [];
        public List<int> OpenBlockers = [];
        public List<int> Children = [];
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

    public Task<IReadOnlyList<Issue>> Stories(CancellationToken ct = default)
    {
        IReadOnlyList<Issue> open = Cards.Where(c => c.Value.ClosedAt is null)
            .Select(c => new Issue(c.Key, c.Value.Title, c.Value.Labels.ToHashSet(), c.Value.Stage, 0, c.Value.OpenBlockers.ToList(), -1, false, 0, 0)).ToList();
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
                Labeled[(story, label)] = DateTimeOffset.UtcNow;
            }
        }
        return Task.CompletedTask;
    }

    public Task RemoveLabel(int story, string label)
    {
        if (Cards[story].Labels.Remove(label)) Lifted[(story, label)] = DateTimeOffset.UtcNow;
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

    // A lift of any hold of the story, whichever label is asked.
    public Dictionary<int, DateTimeOffset> Lifts { get; } = [];

    // When each label was last taken off, by whoever took it, as the provider's events say it.
    public Dictionary<(int Story, string Label), DateTimeOffset> Lifted { get; } = [];

    public Task<DateTimeOffset?> LastLift(int story, IReadOnlyCollection<string> labels, CancellationToken ct = default)
    {
        var lifts = Lifted.Where(p => p.Key.Story == story && labels.Contains(p.Key.Label)).Select(p => (DateTimeOffset?)p.Value);
        return Task.FromResult(lifts.Append(Lifts.TryGetValue(story, out var at) ? at : null).Max());
    }

    public Task Comment(int story, string body)
    {
        Cards[story].Comments.Add(new StoryComment(DateTimeOffset.UtcNow, body, "harness", Cards[story].Comments.Count + 1));
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<StoryComment>> Comments(int story, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<StoryComment>>(Cards.TryGetValue(story, out var card) ? card.Comments.ToList() : []);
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

    public Task<IReadOnlyList<OpenStory>> OpenTitled(string prefix, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<OpenStory>>(Cards.Where(c => c.Value.ClosedAt is null && c.Value.Title.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(c => c.Key)
            .Select(c => new OpenStory(c.Key, c.Value.Title, c.Value.Author, c.Value.Labels.ToHashSet())).ToList());
    }

    public Task<IReadOnlyList<(int Number, string Stage)>> ClosedSince(DateTimeOffset since, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<(int, string)>>([]);
    }

    public Task<int> Children(int story, CancellationToken ct = default)
    {
        return Task.FromResult(Cards[story].Children.Count);
    }

    public Task AddChild(int story, int child, CancellationToken ct = default)
    {
        Cards[story].Children.Add(child);
        return Task.CompletedTask;
    }

    // The versions the board holds, by name.
    public HashSet<string> Versions { get; } = [];

    public Task<bool> HasVersion(string version, CancellationToken ct = default)
    {
        return Task.FromResult(Versions.Contains(version));
    }

    public Task<IReadOnlyList<FiledStory>> Labelled(string label, CancellationToken ct = default)
    {
        return Task.FromResult<IReadOnlyList<FiledStory>>(Cards.Where(c => c.Value.Labels.Contains(label))
            .Select(c => new FiledStory(c.Key, c.Value.Title, c.Value.Body, c.Value.ClosedAt, c.Value.Muted)).ToList());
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
