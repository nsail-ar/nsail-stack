// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text.Json;
using NSail.Harness.Board;

namespace NSail.Harness.GitHub;

// The board as GitHub Issues: a story is an issue, its stage its column on the project (Status),
// its holds and locks labels, its epic the sub-issue parent, its blockers the `blocked by` links.
public sealed class GitHubBoard(GitHubClient gh, string repo, GitHubBoardOptions options) : IBoard
{

    internal const string IssuesQuery = """
        query($o:String!,$n:String!,$c:String,$sf:String!){repository(owner:$o,name:$n){issues(first:100,states:OPEN,after:$c){pageInfo{hasNextPage endCursor} nodes{number title createdAt updatedAt projectItems(first:10){nodes{id updatedAt project{number} fieldValueByName(name:$sf){... on ProjectV2ItemFieldSingleSelectValue{name}}}} milestone{number title dueOn state issues{totalCount}} labels(first:30){nodes{name}} subIssuesSummary{total completed percentCompleted} parent{number milestone{number title state} subIssuesSummary{percentCompleted}} blockedBy(first:50){nodes{number state}} assignees(first:10){nodes{login}}}}}}
        """;

    const string ClosedQuery = """
        query($o:String!,$n:String!,$s:DateTime!,$c:String,$sf:String!){repository(owner:$o,name:$n){issues(first:100,states:CLOSED,after:$c,filterBy:{since:$s},orderBy:{field:UPDATED_AT,direction:DESC}){pageInfo{hasNextPage endCursor} nodes{number closedAt projectItems(first:10){nodes{id project{number} fieldValueByName(name:$sf){... on ProjectV2ItemFieldSingleSelectValue{name}}}}}}}}
        """;

    public string Name => repo;

    public async Task<IReadOnlyList<(int Number, string Stage)>> ClosedSince(DateTimeOffset since, CancellationToken ct = default)
    {
        var closed = new List<(int, string)>();
        string? cursor = null;
        do
        {
            var data = await gh.GraphQl(ClosedQuery, new { o = Owner, n = RepoName, s = since.UtcDateTime.ToString("O"), c = cursor, sf = options.StatusField }, ct);
            var page = data.GetProperty("repository").GetProperty("issues");
            closed.AddRange(page.GetProperty("nodes").EnumerateArray()
                .Where(n => n.GetProperty("closedAt").GetDateTimeOffset() >= since)
                .Select(n => (n.GetProperty("number").GetInt32(), StageIn(n, options.Project))));
            var info = page.GetProperty("pageInfo");
            cursor = info.GetProperty("hasNextPage").GetBoolean() ? info.GetProperty("endCursor").GetString() : null;
        }
        while (cursor is not null);
        return closed;
    }

    // Where a story stands: its column on the board's project, a dash when it has none there.
    internal static string StageIn(JsonElement n, int project)
    {
        return StatusIn(n, project) ?? "-";
    }

    // A milestone as the GraphQL API answers it; null where the issue wears none.
    internal static Milestone? MilestoneIn(JsonElement m)
    {
        if (m.ValueKind != JsonValueKind.Object) return null;
        return new Milestone(m.GetProperty("number").GetInt32(), m.GetProperty("title").GetString() ?? "",
            !m.TryGetProperty("state", out var state) || state.GetString() != "CLOSED",
            m.TryGetProperty("dueOn", out var due) && due.ValueKind == JsonValueKind.String ? due.GetDateTimeOffset() : null,
            m.TryGetProperty("issues", out var issues) && issues.ValueKind == JsonValueKind.Object ? issues.GetProperty("totalCount").GetInt32() : 0,
            m.TryGetProperty("createdAt", out var since) && since.ValueKind == JsonValueKind.String ? since.GetDateTimeOffset() : null);
    }

    // The same as the REST API answers it, where the count is of issues and pull requests alike.
    static Milestone? RestMilestoneIn(JsonElement issue)
    {
        if (!issue.TryGetProperty("milestone", out var m) || m.ValueKind != JsonValueKind.Object) return null;
        return new Milestone(m.GetProperty("number").GetInt32(), m.GetProperty("title").GetString() ?? "", m.GetProperty("state").GetString() != "closed",
            m.TryGetProperty("due_on", out var due) && due.ValueKind == JsonValueKind.String ? due.GetDateTimeOffset() : null,
            (m.TryGetProperty("open_issues", out var open) ? open.GetInt32() : 0) + (m.TryGetProperty("closed_issues", out var closed) ? closed.GetInt32() : 0));
    }

    internal static string? StatusIn(JsonElement n, int project)
    {
        foreach (var item in ItemsOn(n, project))
        {
            if (item.TryGetProperty("fieldValueByName", out var value) && value.ValueKind == JsonValueKind.Object
                && value.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } status)
            {
                return status;
            }
        }
        return null;
    }

    // The issue's items on the project. One the token cannot read comes back null or with no project:
    // it is not the board's, whose project the harness always reads.
    static IEnumerable<JsonElement> ItemsOn(JsonElement n, int project)
    {
        if (!n.TryGetProperty("projectItems", out var items) || items.ValueKind != JsonValueKind.Object
            || !items.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }
        foreach (var item in nodes.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Object
                && item.TryGetProperty("project", out var p) && p.ValueKind == JsonValueKind.Object
                && p.TryGetProperty("number", out var number) && number.ValueKind == JsonValueKind.Number
                && number.GetInt32() == project)
            {
                yield return item;
            }
        }
    }

    string Owner => repo.Split('/')[0];

    string RepoName => repo.Split('/')[1];

    public async Task<IReadOnlyList<Issue>> Stories(CancellationToken ct = default)
    {
        var issues = new List<Issue>();
        string? cursor = null;
        do
        {
            var data = await gh.GraphQl(IssuesQuery, new { o = Owner, n = RepoName, c = cursor, sf = options.StatusField }, ct);
            var page = data.GetProperty("repository").GetProperty("issues");
            foreach (var n in page.GetProperty("nodes").EnumerateArray())
            {
                issues.Add(ParseIssue(n, options.Project));
            }
            var info = page.GetProperty("pageInfo");
            cursor = info.GetProperty("hasNextPage").GetBoolean() ? info.GetProperty("endCursor").GetString() : null;
        }
        while (cursor is not null);
        if (issues.Count == 0) throw new InvalidOperationException("the issue walk came back empty");
        return issues.OrderBy(i => i.Number).ToList();
    }

    internal static Issue ParseIssue(JsonElement n, int project)
    {
        var labels = n.GetProperty("labels").GetProperty("nodes").EnumerateArray()
            .Select(l => l.GetProperty("name").GetString()!).ToHashSet();
        var stage = StageIn(n, project);
        var subs = n.GetProperty("subIssuesSummary");
        var allBlockers = n.GetProperty("blockedBy").GetProperty("nodes").EnumerateArray().ToList();
        // A blocker the token cannot read comes back null: it counts, and nothing says it is open.
        var blockers = allBlockers
            .Where(b => b.ValueKind == JsonValueKind.Object && b.GetProperty("state").GetString() == "OPEN")
            .Select(b => b.GetProperty("number").GetInt32()).ToList();
        var parent = n.GetProperty("parent");
        var hasParent = parent.ValueKind == JsonValueKind.Object;
        return new Issue(
            n.GetProperty("number").GetInt32(),
            n.GetProperty("title").GetString() ?? "",
            labels,
            stage,
            subs.GetProperty("total").GetInt32(),
            blockers,
            hasParent ? Percent(parent.GetProperty("subIssuesSummary")) : -1,
            n.GetProperty("milestone").ValueKind == JsonValueKind.Object,
            hasParent ? parent.GetProperty("number").GetInt32() : 0,
            Percent(subs),
            allBlockers.Count)
        {
            TouchedAt = TouchedIn(n, project),
            CreatedAt = n.TryGetProperty("createdAt", out var created) && created.ValueKind == JsonValueKind.String ? created.GetDateTimeOffset() : null,
            Assignees = n.TryGetProperty("assignees", out var assigned) && assigned.ValueKind == JsonValueKind.Object
                ? assigned.GetProperty("nodes").EnumerateArray().Select(a => a.GetProperty("login").GetString()!).ToList()
                : [],
            Milestone = MilestoneIn(n.GetProperty("milestone")),
            ParentMilestone = hasParent && parent.TryGetProperty("milestone", out var above) ? MilestoneIn(above) : null,
            OpenSubIssues = subs.TryGetProperty("completed", out var done) ? Math.Max(0, subs.GetProperty("total").GetInt32() - done.GetInt32()) : 0,
        };
    }

    // The issue's updatedAt moves on a comment or a label; a column move moves only its item's on the project.
    internal static DateTimeOffset? TouchedIn(JsonElement n, int project)
    {
        var at = Time(n);
        foreach (var item in ItemsOn(n, project))
        {
            if (Time(item) is { } moved && (at is null || moved > at)) at = moved;
        }
        return at;

        static DateTimeOffset? Time(JsonElement e)
        {
            return e.TryGetProperty("updatedAt", out var u) && u.ValueKind == JsonValueKind.String ? u.GetDateTimeOffset() : null;
        }
    }

    static double Percent(JsonElement summary)
    {
        return summary.TryGetProperty("percentCompleted", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : 0;
    }

    public async Task<StoryText> Story(int story, CancellationToken ct = default)
    {
        var body = await gh.Get($"repos/{repo}/issues/{story}", ct);
        return new StoryText(body.GetProperty("title").GetString() ?? "",
            body.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString()! : "",
            body.GetProperty("state").GetString() == "open");
    }

    const string IssueStageQuery = """
        query($o:String!,$n:String!,$i:Int!,$sf:String!){repository(owner:$o,name:$n){issue(number:$i){id projectItems(first:10){nodes{id project{number} fieldValueByName(name:$sf){... on ProjectV2ItemFieldSingleSelectValue{name}}}}}}}
        """;

    const string ProjectQuery = """
        query($o:String!,$p:Int!,$sf:String!){repositoryOwner(login:$o){... on Organization{projectV2(number:$p){id field(name:$sf){... on ProjectV2SingleSelectField{id options{id name}}}}} ... on User{projectV2(number:$p){id field(name:$sf){... on ProjectV2SingleSelectField{id options{id name}}}}}}}
        """;

    // The project's id, its status field's id and each column's option id, read on every write: a column's
    // option id moves when the board's columns are edited, and GitHub refuses a write by the old one.
    async Task<(string Project, string Field, IReadOnlyDictionary<string, string> Options)> ProjectIds(int number, CancellationToken ct)
    {
        var data = await gh.GraphQl(ProjectQuery, new { o = Owner, p = number, sf = options.StatusField }, ct);
        var project = data.GetProperty("repositoryOwner").GetProperty("projectV2");
        var field = project.GetProperty("field");
        if (field.ValueKind != JsonValueKind.Object) throw new InvalidOperationException($"project {number} of {Owner} has no single-select field {options.StatusField}");
        return (project.GetProperty("id").GetString()!, field.GetProperty("id").GetString()!,
            field.GetProperty("options").EnumerateArray().ToDictionary(o => o.GetProperty("name").GetString()!, o => o.GetProperty("id").GetString()!));
    }

    public async Task<string> StageOf(int story, CancellationToken ct = default)
    {
        var data = await gh.GraphQl(IssueStageQuery, new { o = Owner, n = RepoName, i = story, sf = options.StatusField }, ct);
        return StageIn(data.GetProperty("repository").GetProperty("issue"), options.Project);
    }

    async Task<(JsonElement Issue, string? Item)> ItemOf(int story, int project, CancellationToken ct)
    {
        var issue = (await gh.GraphQl(IssueStageQuery, new { o = Owner, n = RepoName, i = story, sf = options.StatusField }, ct)).GetProperty("repository").GetProperty("issue");
        var item = ItemsOn(issue, project)
            .Select(i => i.GetProperty("id").GetString())
            .FirstOrDefault();
        return (issue, item);
    }

    // The story's column; the issue joins the project if it is not in it yet.
    public async Task SetStage(int story, string stage, CancellationToken ct = default)
    {
        var number = options.Project;
        var ids = await ProjectIds(number, ct);
        if (!ids.Options.TryGetValue(stage, out var option))
        {
            throw new GitHubMissingColumnException(number, options.StatusField, stage, ids.Options.Keys);
        }
        var (issue, item) = await ItemOf(story, number, ct);
        var addedHere = false;
        if (item is null)
        {
            try
            {
                var added = await gh.GraphQl("mutation($p:ID!,$c:ID!){addProjectV2ItemById(input:{projectId:$p,contentId:$c}){item{id}}}",
                    new { p = ids.Project, c = issue.GetProperty("id").GetString() }, ct);
                item = added.GetProperty("addProjectV2ItemById").GetProperty("item").GetProperty("id").GetString();
                addedHere = true;
            }
            // A story just created is added by the project's own workflow while this adds it too: the
            // item is there, read it again.
            catch (GitHubException e) when (e.Message.Contains("already exists", StringComparison.OrdinalIgnoreCase))
            {
                item = (await ItemOf(story, number, ct)).Item;
                if (item is null) throw;
            }
        }
        try
        {
            await WriteColumn(ids, item!, option, ct);
        }
        catch (ProviderException) when (addedHere)
        {
            // An item with no column reads as lost: take back the one this call added.
            try
            {
                await gh.GraphQl("mutation($p:ID!,$i:ID!){deleteProjectV2Item(input:{projectId:$p,itemId:$i}){deletedItemId}}",
                    new { p = ids.Project, i = item }, ct);
            }
            catch (ProviderException)
            {
            }
            throw;
        }
    }

    const int ColumnWriteAttempts = 3;

    // The whole operation's ceiling: each attempt may itself wait out the provider's limit, so the attempts' own waits multiply.
    internal TimeSpan ColumnWriteBudget { get; init; } = TimeSpan.FromMinutes(2);

    internal async Task WriteColumn((string Project, string Field, IReadOnlyDictionary<string, string> Options) ids, string item, string option, CancellationToken ct)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(ColumnWriteBudget);
        GitHubException? last = null;
        try
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    await gh.GraphQl("mutation($p:ID!,$i:ID!,$f:ID!,$o:String!){updateProjectV2ItemFieldValue(input:{projectId:$p,itemId:$i,fieldId:$f,value:{singleSelectOptionId:$o}}){projectV2Item{id}}}",
                        new { p = ids.Project, i = item, f = ids.Field, o = option }, budget.Token);
                    return;
                }
                catch (GitHubException e) when (attempt < ColumnWriteAttempts)
                {
                    last = e;
                    await Task.Delay(options.RetryDelay * attempt, budget.Token);
                }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw last ?? new GitHubException(System.Net.HttpStatusCode.RequestTimeout, "the column write ran past its time budget");
        }
    }

    // GitHub's own attachments, the ones a pasted file becomes: uploaded to the repository's id.
    public Uri? Link(int story)
    {
        return new Uri($"https://github.com/{repo}/issues/{story}");
    }

    public async Task<Uri?> Attach(int story, string name, Stream content, string contentType, CancellationToken ct = default)
    {
        _repositoryId ??= (await gh.Get($"repos/{repo}", ct)).GetProperty("id").GetInt64();
        var address = $"https://uploads.github.com/user-attachments/assets?content_type={Uri.EscapeDataString(contentType)}&name={Uri.EscapeDataString(name)}&repository_id={_repositoryId}";
        var uploaded = await gh.Upload(address, content, contentType, ct);
        return uploaded.TryGetProperty("url", out var url) && url.GetString() is { } u ? new Uri(u) : null;
    }

    long? _repositoryId;

    public async Task<bool> TrySetStage(int story, string stage, ILogger log, CancellationToken ct = default)
    {
        try
        {
            await SetStage(story, stage, ct);
            return true;
        }
        catch (Exception e) when (e is ProviderException or GitHubMissingColumnException)
        {
            log.LogWarning("#{Issue}: stage write ({Stage}) failed: {Error}", story, stage, e.Message);
            return false;
        }
    }

    public async Task<IReadOnlySet<string>> Labels(int story, CancellationToken ct = default)
    {
        var body = await gh.Get($"repos/{repo}/issues/{story}", ct);
        return body.GetProperty("labels").EnumerateArray().Select(l => l.GetProperty("name").GetString()!).ToHashSet();
    }

    public async Task AddLabels(int story, params string[] labels)
    {
        await gh.Send(HttpMethod.Post, $"repos/{repo}/issues/{story}/labels", new { labels });
    }

    public async Task RemoveLabel(int story, string label)
    {
        try
        {
            await gh.Send(HttpMethod.Delete, $"repos/{repo}/issues/{story}/labels/{Uri.EscapeDataString(label)}");
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
        }
    }

    public async Task<IReadOnlyList<string>> KnownLabels(CancellationToken ct = default)
    {
        var all = await gh.GetAll($"repos/{repo}/labels?per_page=100", ct: ct);
        return all.Select(l => l.GetProperty("name").GetString()!).ToList();
    }

    // The grey GitHub gives a label nobody chose a colour for.
    const string LabelColor = "ededed";

    public async Task CreateLabel(string label, CancellationToken ct = default)
    {
        try
        {
            await gh.Send(HttpMethod.Post, $"repos/{repo}/labels", new { name = label, color = LabelColor }, ct);
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.UnprocessableEntity && e.Message.Contains("already_exists", StringComparison.Ordinal))
        {
        }
    }

    public async Task Comment(int story, string body)
    {
        await gh.Send(HttpMethod.Post, $"repos/{repo}/issues/{story}/comments", new { body });
    }

    public async Task Amend(int story, StoryComment comment, string body, CancellationToken ct = default)
    {
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/issues/comments/{comment.Id}", new { body }, ct);
    }

    public async Task<IReadOnlyList<StoryComment>> Comments(int story, CancellationToken ct = default)
    {
        var all = await gh.GetAll($"repos/{repo}/issues/{story}/comments?per_page=100", ct: ct);
        return all.Select(c => new StoryComment(c.GetProperty("created_at").GetDateTimeOffset(), c.GetProperty("body").GetString() ?? "",
            GitHubRepository.LoginOf(c), c.TryGetProperty("id", out var id) ? id.GetInt64() : 0)).ToList();
    }

    public async Task<IReadOnlyDictionary<string, DateTimeOffset>> LabeledAt(int story, IReadOnlyCollection<string> labels, CancellationToken ct = default)
    {
        var events = await gh.GetAll($"repos/{repo}/issues/{story}/events?per_page=100", ct: ct);
        return events
            .Where(e => e.GetProperty("event").GetString() == "labeled"
                && e.TryGetProperty("label", out var l) && labels.Contains(l.GetProperty("name").GetString()!))
            .GroupBy(e => e.GetProperty("label").GetProperty("name").GetString()!)
            .ToDictionary(g => g.Key, g => g.Max(e => e.GetProperty("created_at").GetDateTimeOffset()));
    }

    public async Task<IReadOnlyList<LabelEvent>> LabelEvents(int story, IReadOnlyCollection<string> labels, CancellationToken ct = default)
    {
        var events = await gh.GetAll($"repos/{repo}/issues/{story}/events?per_page=100", ct: ct);
        return events
            .Where(e => e.GetProperty("event").GetString() is "labeled" or "unlabeled"
                && e.TryGetProperty("label", out var l) && labels.Contains(l.GetProperty("name").GetString()!))
            .Select(e => new LabelEvent(e.GetProperty("label").GetProperty("name").GetString()!, e.GetProperty("event").GetString() == "labeled",
                e.TryGetProperty("actor", out var a) && a.ValueKind == JsonValueKind.Object ? a.GetProperty("login").GetString() ?? "" : "",
                e.GetProperty("created_at").GetDateTimeOffset()))
            .OrderBy(e => e.At).ToList();
    }

    public async Task UpdateBody(int story, string body, CancellationToken ct = default)
    {
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/issues/{story}", new { body }, ct);
    }

    public async Task Close(int story, CancellationToken ct = default)
    {
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/issues/{story}", new { state = "closed" }, ct);
    }

    public async Task Reopen(int story, CancellationToken ct = default)
    {
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/issues/{story}", new { state = "open" }, ct);
    }

    public async Task<int> CreateStory(string title, string body, IReadOnlyCollection<string> labels, CancellationToken ct = default)
    {
        var created = await gh.Send(HttpMethod.Post, $"repos/{repo}/issues", new { title, body, labels }, ct);
        return created.GetProperty("number").GetInt32();
    }

    public async Task<int> CreateStory(string title, string body, IReadOnlyCollection<string> labels, int milestone, CancellationToken ct = default)
    {
        var created = await gh.Send(HttpMethod.Post, $"repos/{repo}/issues", new { title, body, labels, milestone }, ct);
        return created.GetProperty("number").GetInt32();
    }

    public async Task<int?> FindOpen(string title, IReadOnlyCollection<string> labels, bool exact = true, CancellationToken ct = default)
    {
        var query = $"repos/{repo}/issues?state=open&sort=created&direction=asc&per_page=100"
            + (labels.Count > 0 ? $"&labels={Uri.EscapeDataString(string.Join(',', labels))}" : "");
        var found = await gh.GetAll(query, ct: ct);
        return found
            .Where(i => !i.TryGetProperty("pull_request", out _))
            .Where(i => exact ? i.GetProperty("title").GetString() == title : (i.GetProperty("title").GetString() ?? "").StartsWith(title, StringComparison.Ordinal))
            .Select(i => (int?)i.GetProperty("number").GetInt32())
            .FirstOrDefault();
    }

    public async Task<IReadOnlyList<OpenStory>> OpenTitled(string prefix, CancellationToken ct = default)
    {
        var found = await gh.GetAll($"repos/{repo}/issues?state=open&sort=created&direction=asc&per_page=100", ct: ct);
        return found
            .Where(i => !i.TryGetProperty("pull_request", out _))
            .Where(i => (i.GetProperty("title").GetString() ?? "").StartsWith(prefix, StringComparison.Ordinal))
            .Select(i => new OpenStory(i.GetProperty("number").GetInt32(), i.GetProperty("title").GetString() ?? "",
                i.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object && u.TryGetProperty("login", out var l) ? l.GetString() ?? "" : "",
                i.TryGetProperty("labels", out var ls) && ls.ValueKind == JsonValueKind.Array ? ls.EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToHashSet() : new HashSet<string>()))
            .ToList();
    }

    public async Task<IReadOnlyList<OpenStory>> OpenSaying(string phrase, CancellationToken ct = default)
    {
        var q = Uri.EscapeDataString($"repo:{repo} is:issue is:open in:comments \"{phrase}\"");
        var found = await gh.Get($"search/issues?q={q}&per_page=20", ct);
        return found.GetProperty("items").EnumerateArray()
            .Select(i => new OpenStory(i.GetProperty("number").GetInt32(), i.GetProperty("title").GetString() ?? "",
                i.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object && u.TryGetProperty("login", out var l) ? l.GetString() ?? "" : "",
                i.TryGetProperty("labels", out var ls) && ls.ValueKind == JsonValueKind.Array ? ls.EnumerateArray().Select(x => x.GetProperty("name").GetString()!).ToHashSet() : new HashSet<string>()))
            .ToList();
    }

    public async Task<int> Children(int story, CancellationToken ct = default)
    {
        var data = await gh.GraphQl("query($o:String!,$r:String!,$n:Int!){repository(owner:$o,name:$r){issue(number:$n){subIssuesSummary{total}}}}", new { o = Owner, r = RepoName, n = story }, ct);
        return data.GetProperty("repository").GetProperty("issue").GetProperty("subIssuesSummary").GetProperty("total").GetInt32();
    }

    // GitHub hangs a sub-issue by its issue id, not its number.
    public async Task AddChild(int story, int child, CancellationToken ct = default)
    {
        var id = (await gh.Get($"repos/{repo}/issues/{child}", ct)).GetProperty("id").GetInt64();
        await gh.Send(HttpMethod.Post, $"repos/{repo}/issues/{story}/sub_issues", new { sub_issue_id = id }, ct);
    }

    public async Task RemoveChild(int story, int child, CancellationToken ct = default)
    {
        var id = (await gh.Get($"repos/{repo}/issues/{child}", ct)).GetProperty("id").GetInt64();
        await gh.Send(HttpMethod.Delete, $"repos/{repo}/issues/{story}/sub_issue", new { sub_issue_id = id }, ct);
    }

    // GitHub answers 404 for an issue that hangs under none.
    public async Task<FamilyStory?> Parent(int story, CancellationToken ct = default)
    {
        try
        {
            return Family(await gh.Get($"repos/{repo}/issues/{story}/parent", ct));
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<FamilyStory>> SubIssues(int story, CancellationToken ct = default)
    {
        var all = await gh.GetAll($"repos/{repo}/issues/{story}/sub_issues?per_page=100", ct: ct);
        return all.Select(Family).OfType<FamilyStory>().ToList();
    }

    // An issue of another repository may hang in the tree: its number names no story of this board.
    FamilyStory? Family(JsonElement issue)
    {
        if (issue.TryGetProperty("repository_url", out var url) && url.GetString()?.EndsWith($"/repos/{repo}", StringComparison.OrdinalIgnoreCase) == false) return null;
        int? subs = issue.TryGetProperty("sub_issues_summary", out var summary) && summary.ValueKind == JsonValueKind.Object && summary.TryGetProperty("total", out var total) && total.TryGetInt32(out var count) ? count : null;
        return new FamilyStory(issue.GetProperty("number").GetInt32(), issue.GetProperty("title").GetString() ?? "", issue.GetProperty("state").GetString() == "open") { SubIssues = subs, Milestone = RestMilestoneIn(issue) };
    }

    public async Task<bool> VersionClosed(string version, CancellationToken ct = default)
    {
        return await Milestone(version, ct) is { Closed: true };
    }

    public async Task<Milestone?> Version(string version, CancellationToken ct = default)
    {
        return await Milestone(version, ct) is { } found ? new Milestone(found.Number, version, !found.Closed) : null;
    }

    public async Task<bool> HasVersion(string version, CancellationToken ct = default)
    {
        return await Milestone(version, ct) is not null;
    }

    public async Task SetVersion(int story, string version, CancellationToken ct = default)
    {
        var number = (await Milestone(version, ct))?.Number ?? await OpenMilestone(version, ct);
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/issues/{story}", new { milestone = number }, ct);
    }

    public async Task CloseVersion(string version, CancellationToken ct = default)
    {
        var number = (await Milestone(version, ct))?.Number ?? await OpenMilestone(version, ct);
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/milestones/{number}", new { state = "closed" }, ct);
    }

    // The milestone titled exactly so: the search matches words, so its hits are filtered by title.
    async Task<(int Number, bool Closed)?> Milestone(string title, CancellationToken ct)
    {
        var data = await gh.GraphQl("query($o:String!,$r:String!,$t:String!){repository(owner:$o,name:$r){milestones(first:20,query:$t,states:[OPEN,CLOSED]){nodes{number title state}}}}",
            new { o = Owner, r = RepoName, t = title }, ct);
        foreach (var m in data.GetProperty("repository").GetProperty("milestones").GetProperty("nodes").EnumerateArray())
        {
            if (m.GetProperty("title").GetString() == title) return (m.GetProperty("number").GetInt32(), m.GetProperty("state").GetString() == "CLOSED");
        }
        return null;
    }

    async Task<int> OpenMilestone(string title, CancellationToken ct)
    {
        var created = await gh.Send(HttpMethod.Post, $"repos/{repo}/milestones", new { title }, ct);
        return created.GetProperty("number").GetInt32();
    }

    internal const string MilestonesQuery = """
        query($o:String!,$n:String!,$c:String){repository(owner:$o,name:$n){milestones(first:100,states:[OPEN],after:$c){pageInfo{hasNextPage endCursor} nodes{number title createdAt dueOn state issues{totalCount}}}}}
        """;

    public async Task<IReadOnlyList<Milestone>> Milestones(CancellationToken ct = default)
    {
        var open = new List<Milestone>();
        string? cursor = null;
        do
        {
            var page = (await gh.GraphQl(MilestonesQuery, new { o = Owner, n = RepoName, c = cursor }, ct)).GetProperty("repository").GetProperty("milestones");
            open.AddRange(page.GetProperty("nodes").EnumerateArray().Select(MilestoneIn).OfType<Milestone>());
            var info = page.GetProperty("pageInfo");
            cursor = info.GetProperty("hasNextPage").GetBoolean() ? info.GetProperty("endCursor").GetString() : null;
        }
        while (cursor is not null);
        return open.OrderBy(m => m.Number).ToList();
    }

    public async Task<Milestone?> MilestoneOf(int story, CancellationToken ct = default)
    {
        return RestMilestoneIn(await gh.Get($"repos/{repo}/issues/{story}", ct));
    }

    public async Task SetMilestone(int story, int? milestone, CancellationToken ct = default)
    {
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/issues/{story}", new { milestone }, ct);
    }

    public async Task CloseMilestone(int milestone, CancellationToken ct = default)
    {
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/milestones/{milestone}", new { state = "closed" }, ct);
    }

    // The list answers pull requests too, which wear milestones as issues do.
    public async Task<IReadOnlyList<FamilyStory>> Wearing(int milestone, string? label = null, CancellationToken ct = default)
    {
        var all = await gh.GetAll($"repos/{repo}/issues?milestone={milestone}&state=all&per_page=100" + (label is null ? "" : $"&labels={Uri.EscapeDataString(label)}"), ct: ct);
        return all.Where(i => !i.TryGetProperty("pull_request", out _)).Select(Family).OfType<FamilyStory>().OrderBy(s => s.Number).ToList();
    }

    public async Task<IReadOnlyList<FiledStory>> Labelled(string label, CancellationToken ct = default)
    {
        var all = await gh.GetAll($"repos/{repo}/issues?labels={Uri.EscapeDataString(label)}&state=all&per_page=100", ct: ct);
        return all.Where(i => !i.TryGetProperty("pull_request", out _))
            .Select(i => new FiledStory(i.GetProperty("number").GetInt32(), i.GetProperty("title").GetString() ?? "",
                i.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString()! : "",
                i.TryGetProperty("closed_at", out var c) && c.ValueKind == JsonValueKind.String ? c.GetDateTimeOffset() : null,
                i.TryGetProperty("state_reason", out var r) && r.GetString() == "not_planned") { Milestone = RestMilestoneIn(i) })
            .ToList();
    }

    public async Task<IReadOnlyList<int>> BlockedBy(int story, CancellationToken ct = default)
    {
        var all = await gh.GetAll($"repos/{repo}/issues/{story}/dependencies/blocked_by?per_page=100", ct: ct);
        return all.Select(i => i.GetProperty("number").GetInt32()).ToList();
    }

    // GitHub links a blocker by its issue id, not its number.
    public async Task Block(int story, int blocker, CancellationToken ct = default)
    {
        var id = (await gh.Get($"repos/{repo}/issues/{blocker}", ct)).GetProperty("id").GetInt64();
        await gh.Send(HttpMethod.Post, $"repos/{repo}/issues/{story}/dependencies/blocked_by", new { issue_id = id }, ct);
    }
}
