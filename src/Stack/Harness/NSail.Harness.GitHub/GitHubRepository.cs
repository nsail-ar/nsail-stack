// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using NSail.Harness.Jobs;
using NSail.Harness.Repositories;

namespace NSail.Harness.GitHub;

// The code on GitHub: a story's PRs are titled `{key}#{n}:` or headed `{prefix}/{key}-{n}*` here;
// PR comments share the issues API.
public sealed class GitHubRepository(GitHubClient gh, RepositoryOptions options, StoryNames names, string token) : IRepository
{
    const string PrsQuery = """
        query($o:String!,$n:String!,$c:String){repository(owner:$o,name:$n){pullRequests(first:100,states:OPEN,after:$c){pageInfo{hasNextPage endCursor} nodes{number title headRefName headRefOid baseRefName isDraft mergeable createdAt updatedAt headRepository{nameWithOwner} author{login}}}}}
        """;

    const string StatusesQuery = """
        query($o:String!,$n:String!,$d:Int!){repository(owner:$o,name:$n){defaultBranchRef{target{... on Commit{history(first:$d){nodes{oid status{contexts{context state createdAt}}}}}}}}}
        """;

    const string TagsQuery = """
        query($o:String!,$n:String!,$q:String!){repository(owner:$o,name:$n){refs(refPrefix:"refs/tags/",query:$q,first:100,orderBy:{field:TAG_COMMIT_DATE,direction:DESC}){nodes{name}}}}
        """;

    const string MergedQuery = """
        query($o:String!,$n:String!,$c:String){repository(owner:$o,name:$n){pullRequests(first:100,states:MERGED,orderBy:{field:UPDATED_AT,direction:DESC},after:$c){pageInfo{hasNextPage endCursor} nodes{number title headRefName baseRefName mergedAt updatedAt mergeCommit{oid} headRepository{nameWithOwner} author{login}}}}}
        """;

    static readonly string ToldQuery = MergedQuery.Replace("number title ", "number title body ", StringComparison.Ordinal);

    readonly string repo = options.Name;
    readonly string prefix = options.BranchPrefix;

    public string Name => repo;
    public string DefaultBranch => options.DefaultBranch;

    public string CloneUrl { get; init; } = $"https://github.com/{options.Name}.git";

    // gh, with the token in the lane's GH_TOKEN.
    public string? CredentialHelper => "!gh auth git-credential";

    string Owner => repo.Split('/')[0];

    public async Task<IReadOnlyList<OpenPr>> OpenPrs(CancellationToken ct = default)
    {
        var raw = new List<JsonElement>();
        string? cursor = null;
        do
        {
            var data = await gh.GraphQl(PrsQuery, new { o = Owner, n = repo.Split('/')[1], c = cursor }, ct);
            var page = data.GetProperty("repository").GetProperty("pullRequests");
            raw.AddRange(page.GetProperty("nodes").EnumerateArray());
            var info = page.GetProperty("pageInfo");
            cursor = info.GetProperty("hasNextPage").GetBoolean() ? info.GetProperty("endCursor").GetString() : null;
        }
        while (cursor is not null);

        var open = raw.Where(pr => !pr.GetProperty("isDraft").GetBoolean()).ToList();

        // One wide read of the newest runs; a head it did not bring (a PR gone quiet) is read by its sha.
        var window = await gh.Get($"repos/{repo}/actions/runs?event=pull_request&per_page=100", ct);
        var bySha = window.GetProperty("workflow_runs").EnumerateArray()
            .GroupBy(r => r.GetProperty("head_sha").GetString() ?? "")
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var sha in open.Select(pr => pr.GetProperty("headRefOid").GetString() ?? "").Distinct().Where(sha => !bySha.ContainsKey(sha)))
        {
            bySha[sha] = await gh.GetAll($"repos/{repo}/actions/runs?head_sha={Uri.EscapeDataString(sha)}&event=pull_request&per_page=100", b => b.GetProperty("workflow_runs"), ct: ct);
        }

        return open.Select(pr =>
        {
            var sha = pr.GetProperty("headRefOid").GetString() ?? "";
            var shaRuns = bySha.GetValueOrDefault(sha);
            var ci = pr.GetProperty("mergeable").GetString() == "CONFLICTING" ? CiState.Conflict : CiOf(shaRuns);
            return new OpenPr(pr.GetProperty("number").GetInt32(), pr.GetProperty("title").GetString() ?? "",
                pr.GetProperty("headRefName").GetString() ?? "", sha, ci, repo, pr.GetProperty("updatedAt").GetString() ?? "",
                ci == CiState.Green ? GreenAtOf(shaRuns) : null,
                NestedString(pr, "headRepository", "nameWithOwner"), NestedString(pr, "author", "login"),
                pr.TryGetProperty("baseRefName", out var b) ? b.GetString() ?? "" : "",
                pr.TryGetProperty("createdAt", out var c) && c.ValueKind == JsonValueKind.String ? c.GetDateTimeOffset() : null);
        }).ToList();
    }

    static string NestedString(JsonElement e, string obj, string name)
    {
        return e.TryGetProperty(obj, out var o) && o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) ? v.GetString() ?? "" : "";
    }

    public async Task<IReadOnlyList<PrRef>> PrsOf(int story, string state, CancellationToken ct = default)
    {
        if (state != "open")
        {
            return (await Merged(ct)).Where(m => m.Story == story).Select(m => m.Pr).OrderBy(pr => pr.MergedAt).ToList();
        }
        var result = new List<PrRef>();
        foreach (var pr in await gh.GetAll($"repos/{repo}/pulls?state=open&per_page=100", ct: ct))
        {
            var title = pr.GetProperty("title").GetString() ?? "";
            var head = pr.GetProperty("head").GetProperty("ref").GetString() ?? "";
            if (names.StoryOf(title, head) != story || !IsOwnHead(pr)) continue;
            result.Add(new PrRef(pr.GetProperty("number").GetInt32(), title, head, null, repo));
        }
        return result;
    }

    // Every merged PR of the crew that names a story, by its number. The provider lists them newest
    // change first: the first read takes them all, and a later one stops at the first PR last changed
    // before the newest the read before it saw, less an overlap for a merge the list showed late.
    internal TimeSpan MergedFresh { get; set; } = TimeSpan.FromSeconds(10);
    static readonly TimeSpan MergedOverlap = TimeSpan.FromMinutes(10);
    readonly ConcurrentDictionary<int, (PrRef Pr, int Story)> _merged = new();
    readonly Listing _mergedList = new();

    async Task<IReadOnlyCollection<(PrRef Pr, int Story)>> Merged(CancellationToken ct)
    {
        await Read(_mergedList, MergedQuery, Keep, ct);
        return _merged.Values.ToList();
    }

    // The same list with nothing left out and each PR's description, read only where a build is asked what it carries.
    readonly ConcurrentDictionary<int, MergedPr> _told = new();
    readonly Listing _toldList = new();

    public async Task<IReadOnlyList<MergedPr>> MergedPrs(CancellationToken ct = default)
    {
        await Read(_toldList, ToldQuery, pr =>
        {
            var one = RefOf(pr);
            _told[one.Number] = new MergedPr(one, pr.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString()! : "");
        }, ct);
        return [.. _told.Values];
    }

    // How far a list of merged PRs was read, and when.
    sealed class Listing
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public DateTimeOffset? Through { get; set; }
        public DateTimeOffset ReadAt { get; set; }
    }

    async Task Read(Listing list, string query, Action<JsonElement> keep, CancellationToken ct)
    {
        await list.Gate.WaitAsync(ct);
        try
        {
            if (DateTimeOffset.UtcNow - list.ReadAt < MergedFresh) return;
            var since = list.Through - MergedOverlap;
            DateTimeOffset? newest = null;
            string? cursor = null;
            do
            {
                var data = await gh.GraphQl(query, new { o = Owner, n = repo.Split('/')[1], c = cursor }, ct);
                var page = data.GetProperty("repository").GetProperty("pullRequests");
                var info = page.GetProperty("pageInfo");
                cursor = info.GetProperty("hasNextPage").GetBoolean() ? info.GetProperty("endCursor").GetString() : null;
                foreach (var pr in page.GetProperty("nodes").EnumerateArray())
                {
                    var updated = pr.GetProperty("updatedAt").GetDateTimeOffset();
                    newest ??= updated;
                    if (updated < since)
                    {
                        cursor = null;
                        break;
                    }
                    keep(pr);
                }
            }
            while (cursor is not null);
            list.Through = newest ?? list.Through;
            list.ReadAt = DateTimeOffset.UtcNow;
        }
        finally
        {
            list.Gate.Release();
        }
    }

    void Keep(JsonElement pr)
    {
        var one = RefOf(pr);
        if (names.StoryOf(one.Title, one.Head) is not { } story || !IsCrews(NestedString(pr, "headRepository", "nameWithOwner"), NestedString(pr, "author", "login")))
        {
            _merged.TryRemove(one.Number, out _);
            return;
        }
        _merged[one.Number] = (one, story);
    }

    PrRef RefOf(JsonElement pr)
    {
        var sha = pr.GetProperty("mergeCommit").ValueKind == JsonValueKind.Object ? pr.GetProperty("mergeCommit").GetProperty("oid").GetString() : null;
        return new PrRef(pr.GetProperty("number").GetInt32(), pr.GetProperty("title").GetString() ?? "", pr.GetProperty("headRefName").GetString() ?? "", pr.GetProperty("mergedAt").GetDateTimeOffset(), repo, sha,
            pr.TryGetProperty("baseRefName", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString()! : "");
    }

    // The planner's own rule (SnapshotReader.IsCrews) over the REST shape.
    bool IsOwnHead(JsonElement pr)
    {
        var head = pr.GetProperty("head");
        var headRepo = head.TryGetProperty("repo", out var hr) && hr.ValueKind == JsonValueKind.Object && hr.TryGetProperty("full_name", out var fn) ? fn.GetString() ?? "" : "";
        return IsCrews(headRepo, NestedString(pr, "user", "login"));
    }

    bool IsCrews(string headRepo, string author)
    {
        return string.Equals(headRepo, repo, StringComparison.OrdinalIgnoreCase)
            && (options.Authors.Count == 0 || options.Authors.Contains(author, StringComparer.OrdinalIgnoreCase));
    }

    public async Task<PullRequest> Pr(int number, CancellationToken ct = default)
    {
        var pr = await gh.Get($"repos/{repo}/pulls/{number}", ct);
        var head = pr.GetProperty("head");
        return new PullRequest(number, pr.GetProperty("title").GetString() ?? "", pr.GetProperty("state").GetString() == "open",
            head.GetProperty("ref").GetString() ?? "", head.GetProperty("sha").GetString() ?? "",
            pr.TryGetProperty("mergeable_state", out var ms) && ms.GetString() == "dirty",
            pr.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString()! : "",
            head.TryGetProperty("repo", out var hr) && hr.ValueKind == JsonValueKind.Object ? hr.GetProperty("full_name").GetString() ?? "" : "",
            pr.TryGetProperty("base", out var bs) && bs.ValueKind == JsonValueKind.Object ? bs.GetProperty("ref").GetString() ?? "" : "")
        {
            Merged = pr.TryGetProperty("merged", out var merged) && merged.ValueKind == JsonValueKind.True,
            Author = NestedString(pr, "user", "login"),
            Commits = pr.TryGetProperty("commits", out var commits) && commits.ValueKind == JsonValueKind.Number ? commits.GetInt32() : 0,
        };
    }

    public async Task<IReadOnlyList<PrNote>> Thread(int pr, CancellationToken ct = default)
    {
        var all = new List<PrNote>();
        foreach (var r in await gh.GetAll($"repos/{repo}/pulls/{pr}/reviews?per_page=100", ct: ct))
        {
            if (r.TryGetProperty("submitted_at", out var at) && at.ValueKind == JsonValueKind.String)
            {
                all.Add(new PrNote(at.GetDateTimeOffset(), r.GetProperty("body").GetString() ?? "", LoginOf(r)));
            }
        }
        foreach (var c in await gh.GetAll($"repos/{repo}/issues/{pr}/comments?per_page=100", ct: ct))
        {
            all.Add(new PrNote(c.GetProperty("created_at").GetDateTimeOffset(), c.GetProperty("body").GetString() ?? "", LoginOf(c)));
        }
        return all.OrderBy(b => b.At).ToList();
    }

    // A deleted account's comment has no user: an empty login, which no list of trusted ones holds.
    internal static string LoginOf(JsonElement e)
    {
        return e.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object && u.TryGetProperty("login", out var l) ? l.GetString() ?? "" : "";
    }

    string? _login;

    public async Task<string> Login(CancellationToken ct = default)
    {
        return _login ??= (await gh.Get("user", ct)).GetProperty("login").GetString() ?? "";
    }

    public async Task<IReadOnlyList<string>> Files(int pr, CancellationToken ct = default)
    {
        // 30 pages of 100: GitHub lists no more than 3,000 files of a PR.
        var files = await gh.GetAll($"repos/{repo}/pulls/{pr}/files?per_page=100", maxPages: 30, ct: ct);
        return files.Select(f => $"{f.GetProperty("filename").GetString()} (+{f.GetProperty("additions").GetInt32()} -{f.GetProperty("deletions").GetInt32()})").ToList();
    }

    public async Task Comment(int pr, string body)
    {
        await gh.Send(HttpMethod.Post, $"repos/{repo}/issues/{pr}/comments", new { body });
    }

    public async Task<int> CreatePr(string branch, string title, string body, CancellationToken ct = default, string? onto = null)
    {
        var created = await gh.Send(HttpMethod.Post, $"repos/{repo}/pulls", new { head = branch, @base = onto ?? options.DefaultBranch, title, body }, ct);
        return created.GetProperty("number").GetInt32();
    }

    public async Task ClosePr(int pr, string why, CancellationToken ct = default)
    {
        await Comment(pr, why);
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/pulls/{pr}", new { state = "closed" }, ct);
    }

    public async Task Retarget(int pr, string onto, CancellationToken ct = default)
    {
        await gh.Send(HttpMethod.Patch, $"repos/{repo}/pulls/{pr}", new { @base = onto }, ct);
    }

    public async Task<IReadOnlyList<int>> PrsFrom(string branch, CancellationToken ct = default)
    {
        var prs = await gh.GetAll($"repos/{repo}/pulls?state=all&head={Uri.EscapeDataString($"{Owner}:{branch}")}&per_page=100", ct: ct);
        return [.. prs.Select(pr => pr.GetProperty("number").GetInt32())];
    }

    // gh is the credential with the harness's own token; the empty helper first resets the list, so no
    // machine-wide helper (a window waiting for a click) is asked. The lease names its expected head
    // outright: the remote-tracking refs live in a clone other slots fetch into. The push names the
    // remote by its address: `origin` resolves in a config a seat in any slot of the clone can write.
    public async Task Push(string workDir, string branch, string? startedAt, CancellationToken ct = default)
    {
        // What the push reads from git's output is git's own words: under another locale a refusal is said in its language.
        var env = new Dictionary<string, string> { ["GH_TOKEN"] = token, ["GIT_TERMINAL_PROMPT"] = "0", ["LC_ALL"] = "C" };
        var result = await Lanes.Shell.Run("git", ["-c", "credential.helper=", "-c", "credential.helper=!gh auth git-credential", "push",
            $"--force-with-lease=refs/heads/{branch}:{startedAt}", CloneUrl, $"HEAD:refs/heads/{branch}"],
            workDir, env, TimeSpan.FromMinutes(10), ct: ct);
        if (result.ExitCode == 0) return;
        var said = result.Output.Trim();
        // A refusal is the remote's own word on the ref (a lease that did not hold, a protected branch, a hook). With none,
        // the push did not get that far: a name that did not resolve, a connection lost, a 5xx, a credential not taken.
        if (said.Contains("[rejected]", StringComparison.Ordinal) || said.Contains("[remote rejected]", StringComparison.Ordinal)) throw new InvalidOperationException($"push to {branch} refused: {said}");
        throw result.TimedOut
            ? new ProviderTimeoutException($"push to {branch} timed out", new TimeoutException(said))
            : new ProviderTransportException($"push to {branch} did not reach the remote: {said}", new IOException(said));
    }

    public async Task Merge(int pr, string sha, CancellationToken ct = default)
    {
        // The head is read before the merge: once the merge has gone through, nothing after it may
        // throw, or the caller would report a merged PR as refused.
        var read = await Pr(pr, ct);
        var head = read.HeadRef;
        var ownHead = string.Equals(read.HeadRepo, repo, StringComparison.OrdinalIgnoreCase);
        var merged = await gh.Send(HttpMethod.Put, $"repos/{repo}/pulls/{pr}/merge", new { merge_method = "squash", sha }, ct);
        // A release branch outlives a PR a hand opened from it: its cut and its later fixes still use it.
        if (!ownHead || Jobs.ReleaseJob.IsBranch(head)) return;
        // The provider's list shows a merge a moment late: this harness's own is known at once.
        if (names.StoryOf(read.Title, head) is { } story && merged.ValueKind == JsonValueKind.Object && merged.TryGetProperty("sha", out var commit) && commit.ValueKind == JsonValueKind.String)
        {
            _merged[pr] = (new PrRef(pr, read.Title, head, DateTimeOffset.UtcNow, repo, commit.GetString(), read.Base), story);
        }
        try
        {
            await gh.Send(HttpMethod.Delete, $"repos/{repo}/git/refs/heads/{head}", ct: ct);
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException or TaskCanceledException)
        {
        }
    }

    public async Task<bool> DeletesMergedHeads(CancellationToken ct = default)
    {
        return (await gh.Get($"repos/{repo}", ct)).TryGetProperty("delete_branch_on_merge", out var on) && on.ValueKind == JsonValueKind.True;
    }

    public async Task<Merge?> MergeOf(int story, CancellationToken ct = default)
    {
        // A PR merged into any other branch put nothing on the default one.
        var newest = (await Merged(ct)).Where(m => m.Story == story && m.Pr.OntoDefault(options.DefaultBranch)).Select(m => m.Pr).MaxBy(pr => pr.MergedAt);
        return newest is { MergeSha: { } sha, MergedAt: { } at } ? new Merge(sha, at) : null;
    }

    public async Task<CiState> Ci(string branch, string sha, CancellationToken ct = default)
    {
        var runs = await gh.GetAll($"repos/{repo}/actions/runs?head_sha={Uri.EscapeDataString(sha)}&per_page=100", b => b.GetProperty("workflow_runs"), ct: ct);
        return CiOf(runs.Where(r => r.GetProperty("head_sha").GetString() == sha
            && r.GetProperty("event").GetString() is "pull_request" or "push").ToList());
    }

    public async Task<CiFailure?> Failure(string sha, CancellationToken ct = default)
    {
        var runs = await gh.GetAll($"repos/{repo}/actions/runs?head_sha={Uri.EscapeDataString(sha)}&per_page=100", b => b.GetProperty("workflow_runs"), ct: ct);
        return await FailureOf(runs.Where(r => r.GetProperty("head_sha").GetString() == sha
            && r.GetProperty("event").GetString() is "pull_request" or "push").ToList(), ct);
    }

    public async Task<int> RerunFailed(string sha, CancellationToken ct = default)
    {
        var runs = await gh.GetAll($"repos/{repo}/actions/runs?head_sha={Uri.EscapeDataString(sha)}&per_page=100", b => b.GetProperty("workflow_runs"), ct: ct);
        var red = Latest(runs.Where(r => r.GetProperty("head_sha").GetString() == sha
            && r.GetProperty("event").GetString() is "pull_request" or "push").ToList())
            .Where(r => r.GetProperty("status").GetString() == "completed" && IsRed(Conclusion(r))).ToList();
        // A run that never started (startup_failure, stale) has no failed job to run again.
        if (red.Any(r => Attempt(r) > 1) || red.Any(r => Conclusion(r) is not ("failure" or "timed_out" or "cancelled"))) return 0;
        foreach (var run in red)
        {
            await gh.Send(HttpMethod.Post, $"repos/{repo}/actions/runs/{run.GetProperty("id").GetInt64()}/rerun-failed-jobs", ct: ct);
        }
        return red.Count;
    }

    static int Attempt(JsonElement run)
    {
        return run.TryGetProperty("run_attempt", out var a) && a.ValueKind == JsonValueKind.Number ? a.GetInt32() : 1;
    }

    public async Task<CiFailure?> MainFailure(CancellationToken ct = default)
    {
        var runs = await gh.Get($"repos/{repo}/actions/runs?branch={Uri.EscapeDataString(options.DefaultBranch)}&event=push&status=completed&per_page=50", ct);
        return await FailureOf(runs.GetProperty("workflow_runs").EnumerateArray().ToList(), ct);
    }

    // A run's failed jobs never change once it completed: each attempt is read once, and kept reduced,
    // the newest few hundred runs only.
    const int KeptRuns = 256;
    readonly ConcurrentDictionary<(long Run, int Attempt), List<CiFailure>> _failedJobs = new();

    async Task<CiFailure?> FailureOf(List<JsonElement> runs, CancellationToken ct)
    {
        var failed = Latest(runs).Where(r => r.GetProperty("status").GetString() == "completed" && IsRed(Conclusion(r))).ToList();
        if (failed.Count == 0) return null;
        var jobs = new List<CiFailure>();
        foreach (var run in failed)
        {
            var key = (run.GetProperty("id").GetInt64(), run.TryGetProperty("run_attempt", out var a) ? a.GetInt32() : 1);
            if (!_failedJobs.TryGetValue(key, out var hit))
            {
                hit = [];
                var page = await gh.GetAll($"repos/{repo}/actions/runs/{key.Item1}/jobs?per_page=100", b => b.GetProperty("jobs"), ct: ct);
                foreach (var (id, job, step) in FailedJobs(page))
                {
                    hit.Add(CiFailure.Of(job, step, await LogOf(id, ct)));
                }
                // A run red with no job failed (a workflow that never started) is named by itself.
                if (hit.Count == 0) hit.Add(CiFailure.Of(run.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "", Conclusion(run), ""));
                if (_failedJobs.Count >= KeptRuns) _failedJobs.Clear();
                _failedJobs[key] = hit;
            }
            jobs.AddRange(hit);
        }
        return CiFailure.Of(jobs);
    }

    // A run's failed jobs, each with its first failed step.
    internal static IEnumerable<(long Id, string Job, string Step)> FailedJobs(IEnumerable<JsonElement> jobs)
    {
        foreach (var job in jobs.Where(j => IsRed(Conclusion(j))))
        {
            var steps = job.TryGetProperty("steps", out var s) && s.ValueKind == JsonValueKind.Array ? s.EnumerateArray().ToList() : [];
            var step = steps.FirstOrDefault(st => IsRed(Conclusion(st)));
            yield return (job.GetProperty("id").GetInt64(), job.GetProperty("name").GetString() ?? "",
                step.ValueKind == JsonValueKind.Object ? step.GetProperty("name").GetString() ?? "" : Conclusion(job));
        }
    }

    // A job's log expires with the run's retention: what is gone is said, not thrown.
    async Task<string> LogOf(long job, CancellationToken ct)
    {
        try
        {
            return await gh.GetText($"repos/{repo}/actions/jobs/{job}/logs", ct);
        }
        catch (GitHubException e) when (e.HttpStatus is HttpStatusCode.NotFound or HttpStatusCode.Gone)
        {
            return "(log gone)";
        }
    }

    static string Conclusion(JsonElement e)
    {
        return e.TryGetProperty("conclusion", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : "";
    }

    static bool IsRed(string conclusion)
    {
        return conclusion is "failure" or "timed_out" or "cancelled" or "startup_failure" or "stale";
    }

    // The newest run per workflow at a head.
    static IEnumerable<JsonElement> Latest(List<JsonElement> runs)
    {
        return runs
            .GroupBy(r => r.GetProperty("workflow_id").GetInt64())
            .Select(g => g.OrderBy(r => r.TryGetProperty("run_started_at", out var s) ? s.GetString() : "").Last());
    }

    // When a green head's last workflow finished: a run's updated_at is its completion once completed.
    internal static DateTimeOffset? GreenAtOf(List<JsonElement>? runs)
    {
        if (runs is null || runs.Count == 0) return null;
        return Latest(runs).Select(r => r.TryGetProperty("updated_at", out var u) && u.ValueKind == JsonValueKind.String ? u.GetDateTimeOffset() : (DateTimeOffset?)null).Max();
    }

    internal static CiState CiOf(List<JsonElement>? runs)
    {
        if (runs is null || runs.Count == 0) return CiState.Pending;
        var latest = Latest(runs);
        var pending = false;
        var red = false;
        foreach (var run in latest)
        {
            var status = run.GetProperty("status").GetString();
            var conclusion = Conclusion(run);
            if (status != "completed") pending = true;
            else if (IsRed(conclusion)) red = true;
            else if (conclusion is not ("success" or "skipped" or "neutral")) pending = true;
        }
        return pending ? CiState.Pending : red ? CiState.Red : CiState.Green;
    }

    public async Task<string> Head(string branch, CancellationToken ct = default)
    {
        return (await gh.Get($"repos/{repo}/commits/{branch}", ct)).GetProperty("sha").GetString()!;
    }

    public async Task<IReadOnlyList<DateTimeOffset>> PushTimes(int story, CancellationToken ct = default)
    {
        var times = new List<DateTimeOffset>();
        List<JsonElement> refs;
        try
        {
            refs = await gh.GetAll($"repos/{repo}/git/matching-refs/heads/{names.Branch(prefix, story)}", ct: ct);
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return times;
        }
        foreach (var r in refs)
        {
            var branch = (r.GetProperty("ref").GetString() ?? "")["refs/heads/".Length..];
            if (names.BranchStory(branch) != story) continue;
            try
            {
                var cmp = await gh.Get($"repos/{repo}/compare/{options.DefaultBranch}...{Uri.EscapeDataString(branch)}", ct);
                times.AddRange(cmp.GetProperty("commits").EnumerateArray()
                    .Select(c => c.GetProperty("commit").GetProperty("committer").GetProperty("date").GetDateTimeOffset()));
            }
            catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
            {
            }
        }
        times.Sort();
        return times;
    }

    public async Task SetStatus(string sha, string context, string state, string description, CancellationToken ct = default)
    {
        await gh.Send(HttpMethod.Post, $"repos/{repo}/statuses/{sha}",
            new { state, context, description = description.Length > 140 ? description[..140] : description }, ct);
    }

    public async Task<IReadOnlyList<StatusMark>> Statuses(int depth = 100, CancellationToken ct = default)
    {
        var data = await gh.GraphQl(StatusesQuery, new { o = Owner, n = repo.Split('/')[1], d = depth }, ct);
        var marks = new List<StatusMark>();
        foreach (var commit in data.GetProperty("repository").GetProperty("defaultBranchRef").GetProperty("target").GetProperty("history").GetProperty("nodes").EnumerateArray())
        {
            if (commit.GetProperty("status").ValueKind != JsonValueKind.Object) continue;
            var sha = commit.GetProperty("oid").GetString()!;
            marks.AddRange(commit.GetProperty("status").GetProperty("contexts").EnumerateArray()
                .Where(c => c.GetProperty("state").GetString() is "SUCCESS" or "FAILURE" or "ERROR" or "PENDING")
                .Select(c => new StatusMark(sha, c.GetProperty("context").GetString()!, c.GetProperty("state").GetString() == "SUCCESS", c.GetProperty("createdAt").GetDateTimeOffset(), c.GetProperty("state").GetString() == "PENDING"))
                .OrderByDescending(m => m.At));
        }
        return marks;
    }

    public async Task<IReadOnlySet<string>> RunningWorkflows(CancellationToken ct = default)
    {
        var running = new HashSet<string>();
        foreach (var status in new[] { "queued", "in_progress", "waiting", "pending" })
        {
            var runs = await gh.GetAll($"repos/{repo}/actions/runs?status={status}&per_page=100", b => b.GetProperty("workflow_runs"), ct: ct);
            foreach (var run in runs) running.Add((run.GetProperty("path").GetString() ?? "").Split('/').Last());
        }
        return running;
    }

    public async Task<int> RunsSince(string workflow, DateTimeOffset at, CancellationToken ct = default)
    {
        var runs = await gh.Get($"repos/{repo}/actions/workflows/{workflow}/runs?per_page=5", ct);
        return runs.GetProperty("workflow_runs").EnumerateArray()
            .Count(r => r.GetProperty("created_at").GetDateTimeOffset() > at && r.GetProperty("conclusion").GetString() != "cancelled");
    }

    public async Task Dispatch(string workflow, object inputs, CancellationToken ct = default)
    {
        await gh.Send(HttpMethod.Post, $"repos/{repo}/actions/workflows/{workflow}/dispatches", new { @ref = options.DefaultBranch, inputs }, ct);
    }

    public async Task<IReadOnlyList<Release>> Releases(CancellationToken ct = default)
    {
        // The newest 100, for the readers across products; one product's newest is LatestRelease.
        return ReleasesOf(await gh.Get($"repos/{repo}/releases?per_page={ReleasesPerPage}", ct), out _);
    }

    static IReadOnlyList<Release> ReleasesOf(JsonElement page, out bool full)
    {
        full = page.GetArrayLength() >= ReleasesPerPage;
        return page.EnumerateArray()
            .Where(r => !r.GetProperty("draft").GetBoolean() && r.TryGetProperty("published_at", out var p) && p.ValueKind == JsonValueKind.String)
            .Select(r => new Release(r.GetProperty("tag_name").GetString() ?? "", r.GetProperty("published_at").GetDateTimeOffset(),
                r.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? "" : ""))
            .Where(r => !ReleaseVersion.PreRelease(r.Tag))
            .OrderByDescending(r => r.PublishedAt).ToList();
    }

    // Pages back until a published release carries the prefix: a product idle for longer than one page
    // still has its newest release found. None means the history ended without one; a walk that hit its
    // bound throws, because a prefix of the history must never pass for all of it.
    public async Task<Release?> LatestRelease(string tagPrefix, CancellationToken ct = default)
    {
        for (var page = 1; page <= MaxReleasePages; page++)
        {
            var found = ReleasesOf(await gh.Get($"repos/{repo}/releases?per_page={ReleasesPerPage}&page={page}", ct), out var full)
                .FirstOrDefault(r => r.Tag.StartsWith(tagPrefix, StringComparison.Ordinal));
            if (found is not null) return found;
            if (!full) return null;
        }
        throw new GitHubPageLimitException($"repos/{repo}/releases", MaxReleasePages);
    }

    public async Task<Release?> ReleaseAt(string tag, CancellationToken ct = default)
    {
        try
        {
            var r = await gh.Get($"repos/{repo}/releases/tags/{Uri.EscapeDataString(tag)}", ct);
            return r.GetProperty("draft").GetBoolean() ? null : new Release(tag, r.GetProperty("published_at").GetDateTimeOffset());
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    const int ReleasesPerPage = 100;

    // 3000 releases back: a bound on the walk, far past any product's idle spell.
    internal const int MaxReleasePages = 30;

    // How often, and how far apart, a tag the releases API does not see yet is asked again (Settled).
    internal const int TagSettleAttempts = 6;
    internal static readonly TimeSpan TagSettleWait = TimeSpan.FromSeconds(5);

    public async Task CreateRelease(string tag, CancellationToken ct = default, string? previous = null, bool latest = true)
    {
        try
        {
            if (previous is null)
            {
                await Settled(() => gh.Send(HttpMethod.Post, $"repos/{repo}/releases", Page(("generate_release_notes", true)), ct), ct);
                return;
            }
            // The release's own call takes no tag to write its notes from: they are asked for first, and sent as its body.
            var notes = await Settled(() => gh.Send(HttpMethod.Post, $"repos/{repo}/releases/generate-notes", new { tag_name = tag, previous_tag_name = previous }, ct), ct);
            var body = notes.ValueKind == JsonValueKind.Object && notes.TryGetProperty("body", out var written) && written.ValueKind == JsonValueKind.String ? written.GetString() : "";
            await Settled(() => gh.Send(HttpMethod.Post, $"repos/{repo}/releases", Page(("body", body)), ct), ct);
        }
        // GitHub refuses a second release of one tag: the first one stands.
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.UnprocessableEntity && e.Message.Contains("already_exists", StringComparison.Ordinal))
        {
        }

        Dictionary<string, object?> Page((string Name, object? Value) notes)
        {
            var page = new Dictionary<string, object?> { ["tag_name"] = tag, ["name"] = tag, [notes.Name] = notes.Value };
            if (ReleaseVersion.PreRelease(tag)) page["prerelease"] = true;
            // The code host makes no pre-release the latest, and refuses one sent as it.
            if (!latest || ReleaseVersion.PreRelease(tag)) page["make_latest"] = "false";
            return page;
        }
    }

    // A draft until its last file is on it, so a cut that fails between leaves no published page short of
    // files; a page already published takes the files it lacks.
    public async Task PublishRelease(string tag, IReadOnlyList<string> files, CancellationToken ct = default, bool latest = true)
    {
        JsonElement release;
        try
        {
            release = await gh.Get($"repos/{repo}/releases/tags/{Uri.EscapeDataString(tag)}", ct);
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            release = await Settled(() => gh.Send(HttpMethod.Post, $"repos/{repo}/releases", new { tag_name = tag, name = tag, draft = true, generate_release_notes = true }, ct), ct);
        }
        var held = release.GetProperty("assets").EnumerateArray().Select(a => a.GetProperty("name").GetString()).ToHashSet(StringComparer.Ordinal);
        var template = release.GetProperty("upload_url").GetString()!;
        var upload = template[..template.IndexOf('{', StringComparison.Ordinal)];
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            if (held.Contains(name)) continue;
            await using var content = File.OpenRead(file);
            await gh.Upload($"{upload}?name={Uri.EscapeDataString(name)}", content, "application/octet-stream", ct);
        }
        if (!release.GetProperty("draft").GetBoolean()) return;
        var id = release.GetProperty("id").GetInt64();
        // A draft is never the latest: which release is, is said as the page is published.
        object publish = latest ? new { draft = false } : new { draft = false, make_latest = "false" };
        await Settled(() => gh.Send(HttpMethod.Patch, $"repos/{repo}/releases/{id}", publish, ct), ct);
    }

    // A tag pushed a moment ago is not yet a tag to the releases API: it answers "must have a valid tag"
    // for some seconds after the push has landed. That one answer is waited out; any other is the caller's.
    async Task<JsonElement> Settled(Func<Task<JsonElement>> send, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await send();
            }
            catch (GitHubException e) when (attempt < TagSettleAttempts && e.HttpStatus == HttpStatusCode.UnprocessableEntity && e.Message.Contains("must have a valid tag", StringComparison.Ordinal))
            {
                await gh.Delay(TagSettleWait, ct);
            }
        }
    }

    public async Task<string> Commit(string branch, string path, string content, string message, CancellationToken ct = default, string? from = null)
    {
        var head = from ?? await Head(options.DefaultBranch, ct);
        await gh.Send(HttpMethod.Post, $"repos/{repo}/git/refs", new { @ref = $"refs/heads/{branch}", sha = head }, ct);
        var escaped = string.Join('/', path.Split('/').Select(Uri.EscapeDataString));
        var current = await gh.Get($"repos/{repo}/contents/{escaped}?ref={Uri.EscapeDataString(branch)}", ct);
        var written = await gh.Send(HttpMethod.Put, $"repos/{repo}/contents/{escaped}", new
        {
            message,
            content = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(content)),
            sha = current.GetProperty("sha").GetString(),
            branch,
        }, ct);
        return written.GetProperty("commit").GetProperty("sha").GetString()!;
    }

    public async Task<IReadOnlyList<(int Story, PrRef Pr)>> MergedInto(string prefix, CancellationToken ct = default)
    {
        return [.. (await Merged(ct)).Where(m => m.Pr.Base.StartsWith(prefix, StringComparison.Ordinal)).Select(m => (m.Story, m.Pr)).OrderBy(m => m.Pr.MergedAt)];
    }

    public async Task<IReadOnlyList<string>> Branches(string prefix, CancellationToken ct = default)
    {
        try
        {
            return [.. (await gh.GetAll($"repos/{repo}/git/matching-refs/heads/{prefix}", ct: ct)).Select(r => (r.GetProperty("ref").GetString() ?? "")["refs/heads/".Length..])];
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return [];
        }
    }

    public async Task<string?> NewestTag(string prefix, CancellationToken ct = default)
    {
        // The query matches anywhere in the name: the prefix is checked here.
        var data = await gh.GraphQl(TagsQuery, new { o = Owner, n = repo.Split('/')[1], q = prefix }, ct);
        return data.GetProperty("repository").GetProperty("refs").GetProperty("nodes").EnumerateArray()
            .Select(t => t.GetProperty("name").GetString() ?? "")
            .FirstOrDefault(name => name.StartsWith(prefix, StringComparison.Ordinal) && !ReleaseVersion.PreRelease(name));
    }

    // A reference that does not exist (a pin's tag not cut yet) holds nothing.
    public async Task<bool> Holds(string reference, string sha, CancellationToken ct = default)
    {
        return await Reaches(reference, sha, ct) == true;
    }

    public async Task<bool?> Reaches(string reference, string sha, CancellationToken ct = default)
    {
        try
        {
            var compare = await gh.Get($"repos/{repo}/compare/{sha}...{reference}", ct);
            return compare.GetProperty("status").GetString() is "ahead" or "identical";
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<Merge>> Changes(string path, DateTimeOffset since, CancellationToken ct = default)
    {
        var at = since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);
        var commits = await gh.GetAll($"repos/{repo}/commits?sha={Uri.EscapeDataString(options.DefaultBranch)}&path={Uri.EscapeDataString(path)}&since={at}&per_page=100", ct: ct);
        return commits
            .Select(c => new Merge(c.GetProperty("sha").GetString()!, c.GetProperty("commit").GetProperty("committer").GetProperty("date").GetDateTimeOffset()))
            .OrderBy(c => c.At).ToList();
    }

    public async Task<string?> FileAt(string path, string reference, CancellationToken ct = default)
    {
        try
        {
            var file = await gh.Get($"repos/{repo}/contents/{string.Join('/', path.Split('/').Select(Uri.EscapeDataString))}?ref={Uri.EscapeDataString(reference)}", ct);
            if (file.ValueKind != JsonValueKind.Object || !file.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.String) return null;
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(content.GetString()!));
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<string?> Variable(string name, CancellationToken ct = default)
    {
        var v = await gh.Get($"repos/{repo}/actions/variables/{name}", ct);
        return v.GetProperty("value").GetString();
    }
}
