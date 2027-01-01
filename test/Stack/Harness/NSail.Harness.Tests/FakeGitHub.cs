// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSail.Harness.GitHub;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Locks;
using NSail.Harness.Planning;
using NSail.Harness.Repositories;
using NSail.Harness.Watching;

namespace NSail.Harness.Tests;

// GitHub as one idle harness reads it: a board of open stories, some locked by another machine, open
// PRs whose heads fell out of the newest runs. A REST read answers its ETag and 304 when it is sent
// back unchanged, as GitHub does; a 304 is the call GitHub does not count against the quota. Each
// call is recorded with whether it was billed.
sealed class FakeGitHub : HttpMessageHandler
{
    public const string Repo = "acme/app";
    const string Api = $"/repos/{Repo}/";
    const string Key = "app";
    const string LockRefs = $"{Api}git/refs/locks/{Key}-";

    static int _instances;

    readonly Lock _gate = new();
    readonly List<(string Call, bool Billed)> _calls = [];
    // RefLock keeps a lock's tag and SnapshotReader a PR's thread by its updatedAt for the process: each
    // fake's tags and PR updates are its own, so what one test read is never another's.
    readonly int _instance = Interlocked.Increment(ref _instances);
    string Tags => $"tag{_instance}x";
    string PrUpdated => new DateTimeOffset(2026, 11, 8, 0, 0, 0, TimeSpan.Zero).AddSeconds(_instance).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    public int Prs { get; init; }

    // Open PRs of the crew that name no story, after the stories' ones: `chore: tidy n` on `chore/tidy-n`.
    public int Unlinked { get; init; }
    public int[] Locked { get; init; } = [];

    // The version of the one open PR that moves a pin, `stack: v{version}` on `stack/v{version}`; null with none.
    public string? Pin { get; init; }

    // The stories whose PR merged and a version shipped, by the merge: they wait for their walk.
    public Dictionary<int, string> Shipped { get; init; } = [];

    // The locks that are no story's, a cut's: `release-acme`.
    public string[] Cuts { get; init; } = [];

    // How long ago another machine's harness last renewed every lock; past Markers.ClaimLapse a sweep releases it.
    public TimeSpan LockAge { get; init; } = TimeSpan.FromMinutes(5);

    // When set, every read of a lock's ref answers this.
    public HttpStatusCode? LockReadAnswer { get; set; }

    // When set, every listing of the locks from this one on (the first is 1) answers 500.
    public int? LockListFailsFrom { get; init; }

    // When set, every read of a lock holder's tag answers this.
    public HttpStatusCode? TagReadAnswer { get; init; }

    int _lockLists;

    // What the first lock deletes answer, one a delete, null a connection lost before the answer; the
    // rest answer 204 and the lock is gone.
    public Queue<HttpStatusCode?> LockDeletes { get; init; } = new();

    // When set, every lock delete answers 403 with no calls left and the quota's reset this far ahead.
    public TimeSpan? LockDeleteLimitedFor { get; init; }

    readonly HashSet<string> _released = [];

    public int Deletes => Calls.Count(c => c.Call.StartsWith($"DELETE {LockRefs}", StringComparison.Ordinal));
    public string Main { get; set; } = "m1";

    // The labels the repository holds, and what a read of them and a create answer.
    public List<string> Known { get; init; } = [.. Labels.All];
    public HttpStatusCode LabelsRead { get; init; } = HttpStatusCode.OK;
    public HttpStatusCode LabelCreate { get; init; } = HttpStatusCode.Created;
    public string LabelRefusal { get; init; } = """{"message":"Resource not accessible by personal access token"}""";

    // The stories that hang under one, by its number, and the closed ones among them all.
    public Dictionary<int, int[]> SubIssues { get; init; } = [];
    public int[] Closed { get; init; } = [];

    public IReadOnlyList<string> LabelWrites => Calls.Select(c => c.Call).Where(c => !c.StartsWith("GET ", StringComparison.Ordinal) && c.Contains("/labels", StringComparison.Ordinal)).ToList();

    // When set, every REST read answers 403 with no calls left and the quota's reset this far ahead.
    public TimeSpan? RestLimitedFor { get; set; }

    // How many merged-PR reads answer 401 Bad credentials, as GitHub refuses a valid token now and then.
    public int MergedRefused { get; set; }

    // The bodies the first open-PR reads answer 200 with, one a read, ahead of the open PRs.
    public Queue<string> OpenPrsAnswers { get; init; } = new();

    public IReadOnlyList<(string Call, bool Billed)> Calls
    {
        get { lock (_gate) return _calls.ToList(); }
    }

    public int Count => Calls.Count;

    // The REST calls GitHub counts, from the index-th call on, by call site.
    public IReadOnlyList<string> Billed(int from = 0)
    {
        return Calls.Skip(from).Where(c => c.Billed && !c.Call.StartsWith("POST /graphql", StringComparison.Ordinal)).Select(c => c.Call).ToList();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.PathAndQuery;
        if (request.Method == HttpMethod.Post && path == "/graphql")
        {
            var query = await request.Content!.ReadAsStringAsync(ct);
            Record($"POST /graphql {Name(query)}", true);
            if (Name(query) == "UpdateRefs") return Json(request, HttpStatusCode.OK, UpdateRefs(request, query));
            if (Name(query) == "Merged" && MergedRefused > 0)
            {
                MergedRefused--;
                return Json(request, HttpStatusCode.Unauthorized, RecordedAnswers.BadCredentials);
            }
            if (Name(query) == "OpenPrs" && OpenPrsAnswers.TryDequeue(out var answer))
            {
                return Json(request, HttpStatusCode.OK, answer);
            }
            return Json(request, HttpStatusCode.OK, Graph(query));
        }
        if (RestLimitedFor is { } wait)
        {
            Record($"{request.Method} {path}", true);
            return Limited(request, wait);
        }
        if (request.Method == HttpMethod.Delete && path.StartsWith(LockRefs, StringComparison.Ordinal))
        {
            Record($"{request.Method} {path}", true);
            if (LockDeleteLimitedFor is { } limit) return Limited(request, limit);
            if (LockDeletes.TryDequeue(out var answer))
            {
                if (answer is not { } status) throw new HttpRequestException("The response ended prematurely.");
                return Json(request, status, """{"message":"Server Error","documentation_url":"https://docs.github.com/rest/git/refs#delete-a-reference"}""");
            }
            lock (_gate) _released.Add(path[LockRefs.Length..]);
            return new HttpResponseMessage(HttpStatusCode.NoContent) { RequestMessage = request };
        }
        if (LockReadAnswer is { } refused && path.StartsWith($"{Api}git/ref/locks/", StringComparison.Ordinal))
        {
            Record($"{request.Method} {path}", true);
            return Json(request, refused, """{"message":"Server Error"}""");
        }
        if (path.StartsWith($"{Api}git/matching-refs/locks/", StringComparison.Ordinal) && Interlocked.Increment(ref _lockLists) >= LockListFailsFrom)
        {
            Record($"{request.Method} {path}", true);
            return Json(request, HttpStatusCode.InternalServerError, """{"message":"Server Error"}""");
        }
        if (TagReadAnswer is { } untold && path.StartsWith($"{Api}git/tags/", StringComparison.Ordinal))
        {
            Record($"{request.Method} {path}", true);
            return Json(request, untold, """{"message":"Server Error"}""");
        }
        if (path.StartsWith($"{Api}labels", StringComparison.Ordinal))
        {
            var sent = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Record($"{request.Method} {path}{(sent.Length > 0 ? $" {sent}" : "")}", true);
            if (request.Method != HttpMethod.Post) return Json(request, LabelsRead, JsonSerializer.Serialize(Known.Select(name => new { name })));
            if (LabelCreate == HttpStatusCode.Created) lock (_gate) Known.Add(JsonDocument.Parse(sent).RootElement.GetProperty("name").GetString()!);
            return Json(request, LabelCreate, LabelCreate == HttpStatusCode.Created ? "{}" : LabelRefusal);
        }
        // Hanging a sub-issue is not modelled: only the reads are answered.
        if (request.Method != HttpMethod.Get && (Asked(path, "parent") ?? Asked(path, "sub_issues")) is not null) throw new InvalidOperationException($"the fake GitHub has no answer for {request.Method} {path}");
        if (Asked(path, "parent") is { } orphan && !SubIssues.Values.Any(s => s.Contains(orphan)))
        {
            Record($"{request.Method} {path}", true);
            return Json(request, HttpStatusCode.NotFound, RecordedAnswers.NoParent);
        }
        var body = Rest(path);
        var tag = $"\"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))[..16]}\"";
        if (request.Headers.IfNoneMatch.Any(t => t.Tag == tag))
        {
            Record($"{request.Method} {path}", false);
            return new HttpResponseMessage(HttpStatusCode.NotModified) { RequestMessage = request, Content = new StringContent("") };
        }
        Record($"{request.Method} {path}", true);
        var response = Json(request, HttpStatusCode.OK, body);
        response.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(tag);
        return response;
    }

    // The issue a read asks this of (`issues/<n>/parent`, `issues/<n>/sub_issues`), its query aside.
    static int? Asked(string path, string what)
    {
        var asked = System.Text.RegularExpressions.Regex.Match(path, $@"(?:^|/)issues/(\d+)/{what}(?:\?|$)");
        return asked.Success ? int.Parse(asked.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
    }

    // An issue as the REST API lays it, as far as the board reads it.
    object Issue(int n)
    {
        return new { id = 1000 + n, number = n, title = $"story {n}", state = Closed.Contains(n) ? "closed" : "open", repository_url = $"https://api.github.com/repos/{Repo}" };
    }

    void Record(string call, bool billed)
    {
        lock (_gate) _calls.Add((call, billed));
    }

    static HttpResponseMessage Limited(HttpRequestMessage request, TimeSpan wait)
    {
        var limited = Json(request, HttpStatusCode.Forbidden, """{"message":"API rate limit exceeded"}""");
        limited.Headers.Add("x-ratelimit-remaining", "0");
        limited.Headers.Add("x-ratelimit-reset", (DateTimeOffset.UtcNow + wait).ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        return limited;
    }

    // The locks a sweep has not deleted, by what follows the key.
    IEnumerable<string> Held
    {
        get
        {
            lock (_gate) return Locked.Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)).Concat(Cuts).Where(l => !_released.Contains(l)).ToList();
        }
    }

    static HttpResponseMessage Json(HttpRequestMessage request, HttpStatusCode status, string body)
    {
        return new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    static string Name(string query)
    {
        return query.Contains("updateRefs(", StringComparison.Ordinal) ? "UpdateRefs"
            : query.Contains("states:MERGED", StringComparison.Ordinal) ? "Merged"
            : query.Contains("pullRequests(", StringComparison.Ordinal) ? "OpenPrs"
            : query.Contains("defaultBranchRef", StringComparison.Ordinal) ? "Statuses"
            : query.Contains("states:CLOSED", StringComparison.Ordinal) ? "ClosedSince"
            : query.Contains("issues(", StringComparison.Ordinal) ? "Stories"
            : "other";
    }

    // Story n has PR n's head when n ≤ Prs; the locked stories are claimed by another machine.
    IEnumerable<int> Stories => Enumerable.Range(1, Math.Max(Prs, Locked.Concat(Shipped.Keys).DefaultIfEmpty(0).Max()) + 1);

    static string Sha(int pr)
    {
        return $"head{pr}";
    }

    public const string UpdateRefsPreview = "application/vnd.github.update-refs-preview+json";

    // `updateRefs` is in the schema only under its preview's media type, and refuses the whole update when
    // one of its refs points at a tag, as every lock's does. The refs that point at a commit are not modelled.
    string UpdateRefs(HttpRequestMessage request, string query)
    {
        if (!request.Headers.Accept.Any(a => a.MediaType == UpdateRefsPreview)) return RecordedAnswers.GraphQlUndefinedField;
        if (!Held.Any(l => query.Contains($"\"refs/locks/{Key}-{l}\"", StringComparison.Ordinal))) throw new InvalidOperationException($"the fake GitHub has no answer for {query}");
        return JsonSerializer.Serialize(new { data = new { updateRefs = (object?)null }, errors = new[] { new { path = new[] { "updateRefs" }, message = RecordedAnswers.RefAtATag } } });
    }

    string Graph(string query)
    {
        var data = Name(query) switch
        {
            "OpenPrs" => new { repository = new { pullRequests = new
            {
                pageInfo = new { hasNextPage = false, endCursor = (string?)null },
                nodes = Enumerable.Range(1, Prs).Select(n => new
                {
                    number = 100 + n, title = $"app#{n}: story {n}", headRefName = $"story/app-{n}", headRefOid = Sha(n), isDraft = false,
                    mergeable = "MERGEABLE", createdAt = "2026-11-01T00:00:00Z", updatedAt = PrUpdated, headRepository = new { nameWithOwner = Repo }, author = new { login = "bot" },
                }).Concat(Enumerable.Range(1, Unlinked).Select(n => new
                {
                    number = 200 + n, title = $"chore: tidy {n}", headRefName = $"chore/tidy-{n}", headRefOid = Sha(200 + n), isDraft = false,
                    mergeable = "MERGEABLE", createdAt = "2026-11-01T00:00:00Z", updatedAt = PrUpdated, headRepository = new { nameWithOwner = Repo }, author = new { login = "bot" },
                })).Concat(Enumerable.Range(1, Pin is null ? 0 : 1).Select(n => new
                {
                    number = 300 + n, title = $"stack: v{Pin}", headRefName = $"stack/v{Pin}", headRefOid = Sha(300 + n), isDraft = false,
                    mergeable = "MERGEABLE", createdAt = "2026-11-01T00:00:00Z", updatedAt = PrUpdated, headRepository = new { nameWithOwner = Repo }, author = new { login = "bot" },
                })),
            } } } as object,
            "Statuses" => new { repository = new { defaultBranchRef = new { target = new { history = new { nodes = Array.Empty<object>() } } } } },
            "ClosedSince" => new { repository = new { issues = new { pageInfo = new { hasNextPage = false, endCursor = (string?)null }, nodes = Array.Empty<object>() } } },
            "Merged" => new { repository = new { pullRequests = new
            {
                pageInfo = new { hasNextPage = false, endCursor = (string?)null },
                nodes = Shipped.Select(s => new
                {
                    number = 200 + s.Key, title = $"app#{s.Key}: story {s.Key}", headRefName = $"story/app-{s.Key}", updatedAt = PrUpdated, mergedAt = PrUpdated,
                    mergeCommit = new { oid = s.Value }, headRepository = new { nameWithOwner = Repo }, author = new { login = "bot" },
                }),
            } } },
            "Stories" => new { repository = new { issues = new
            {
                pageInfo = new { hasNextPage = false, endCursor = (string?)null },
                nodes = Stories.Select(n => new
                {
                    number = n, title = $"story {n}", createdAt = "2026-11-01T00:00:00Z", updatedAt = "2026-11-08T00:00:00Z",
                    projectItems = new { nodes = new[] { new { id = $"i{n}", updatedAt = "2026-11-08T00:00:00Z", project = new { number = 1 }, fieldValueByName = new { name = Shipped.ContainsKey(n) ? Stages.Released : Locked.Contains(n) ? Stages.InProgress : Stages.Ready } } } },
                    milestone = Shipped.ContainsKey(n) ? new { number = 1, title = "app/v1.0.0", dueOn = (string?)null, state = "CLOSED", issues = new { totalCount = Shipped.Count } } : null,
                    labels = new { nodes = Locked.Contains(n) ? new[] { new { name = Labels.Claimed } } : [] },
                    subIssuesSummary = new { total = 0, percentCompleted = 0 },
                    parent = (object?)null,
                    blockedBy = new { nodes = Array.Empty<object>() },
                }),
            } } },
            _ => throw new InvalidOperationException($"the fake GitHub has no answer for {query}"),
        };
        return JsonSerializer.Serialize(new { data });
    }

    string Rest(string path)
    {
        if (path.StartsWith(Api, StringComparison.Ordinal)) path = path[Api.Length..];
        var holder = JsonSerializer.Serialize(new LockHolder("other", "job", "Dev", DateTimeOffset.UtcNow - LockAge, "zzzz"));
        return path switch
        {
            _ when path.StartsWith("actions/runs?head_sha=", StringComparison.Ordinal) => Runs(path.Split('=', '&')[1]),
            _ when path.StartsWith("actions/runs", StringComparison.Ordinal) => """{"workflow_runs":[]}""",
            _ when path.StartsWith("commits/", StringComparison.Ordinal) => JsonSerializer.Serialize(new { sha = Main }),
            _ when path.StartsWith("releases", StringComparison.Ordinal) => "[]",
            _ when path.StartsWith("actions/variables/", StringComparison.Ordinal) => JsonSerializer.Serialize(new { value = path["actions/variables/".Length..] }),
            _ when path.StartsWith("git/matching-refs/locks/", StringComparison.Ordinal) => JsonSerializer.Serialize(Held.Select(l => new { @ref = $"refs/locks/{Key}-{l}", @object = new { sha = $"{Tags}{l}", type = "tag" } })),
            _ when path.StartsWith($"git/ref/locks/{Key}-", StringComparison.Ordinal) => JsonSerializer.Serialize(new { @object = new { sha = $"{Tags}{path[$"git/ref/locks/{Key}-".Length..]}", type = "tag" } }),
            _ when path.StartsWith("git/tags/", StringComparison.Ordinal) => JsonSerializer.Serialize(new { message = holder }),
            _ when Asked(path, "parent") is { } child => JsonSerializer.Serialize(Issue(SubIssues.First(s => s.Value.Contains(child)).Key)),
            _ when Asked(path, "sub_issues") is { } parent => JsonSerializer.Serialize(SubIssues.GetValueOrDefault(parent, []).Select(Issue)),
            _ when path.Contains("/events", StringComparison.Ordinal) => """[{"event":"labeled","label":{"name":"claimed"},"created_at":"2026-11-08T00:00:00Z"}]""",
            _ when path.Contains("/reviews", StringComparison.Ordinal) || path.Contains("/comments", StringComparison.Ordinal) => "[]",
            "/user" => """{"login":"bot"}""",
            _ => throw new InvalidOperationException($"the fake GitHub has no answer for {path}"),
        };
    }

    static string Runs(string sha)
    {
        return JsonSerializer.Serialize(new { workflow_runs = new[] { new
        {
            id = 1, workflow_id = 1, head_sha = sha, @event = "pull_request", status = "completed", conclusion = "success",
            run_started_at = "2026-11-08T00:00:00Z", updated_at = "2026-11-08T00:10:00Z", path = ".github/workflows/ci.yml",
        } } });
    }

    // The harness over this GitHub: its real board, repository and locks, a loop in Live with no worker
    // (it plans nothing and starts nothing, so a pass is only its reads), and its own temporary root.
    public sealed class Harness : IDisposable
    {
        readonly string _root = Directory.CreateTempSubdirectory("fake-github").FullName;
        readonly HarnessMetrics _metrics = new();

        public HarnessLoop Loop { get; }

        public Lifetime Host { get; } = new();

        public Harness(FakeGitHub hub, HarnessOptions? options = null, ILogger<HarnessLoop>? log = null, string? remote = null, HttpMessageHandler? tenants = null, IRepository? pinned = null, IPressure? pressure = null)
        {
            var o = options ?? new HarnessOptions { Machine = "box", Mode = HarnessMode.Live, Repositories = [new RepositoryOptions { Name = Repo }] };
            var gh = new GitHubClient(new HttpClient(hub) { BaseAddress = new Uri("https://api.github.com/") }) { Delay = (_, _) => Task.CompletedTask };
            var board = new GitHubBoard(gh, Repo, new GitHubBoardOptions { Repository = Repo, Project = 1 });
            var repo = new GitHubRepository(gh, o.Repositories[0], o.Names(), "t");
            var repos = new RepositorySet(pinned is null ? [(repo, o.Repositories[0])] : [(repo, o.Repositories[0]), (pinned, o.Repositories[1])]);
            var locks = new RefLock(gh, Repo, Key, "main");
            var leases = new BuildLeases(1);
            var workspace = new Workspace(Path.Combine(_root, "ws"), remote ?? $"https://example.com/{Repo}.git", null, 1, "Gru", "gru@example.com");
            var jobs = new JobContext(board, repos, new Dictionary<string, Workspace> { [Repo] = workspace }, new NoAgent(), o, [], NullLoggerFactory.Instance, leases) { Pressure = pressure ?? new ProcPressure() };
            var history = new JobHistory(Path.Combine(_root, "history"));
            Loop = new HarnessLoop(new SnapshotReader(board, repos, locks, o), board, locks, workspace, history,
                new JobStats(null), jobs, leases, null!, Options.Create(o), Host, _metrics, new WatchState(null), new HarnessState(Path.Combine(_root, "state")),
                log ?? NullLogger<HarnessLoop>.Instance) { Tenants = new LiveBuilds(jobs, history, tenants) };
        }

        // Starts the loop and waits for its first pass.
        public async Task<Pass> Start()
        {
            await Loop.StartAsync(CancellationToken.None);
            return await NextPass(null);
        }

        // The pass after `after`, within a few seconds.
        public async Task<Pass> NextPass(Pass? after, TimeSpan? within = null)
        {
            var until = DateTimeOffset.UtcNow + (within ?? TimeSpan.FromSeconds(10));
            while (DateTimeOffset.UtcNow < until)
            {
                if (Loop.Last is { } last && !ReferenceEquals(last, after)) return last;
                await Task.Delay(20);
            }
            throw new TimeoutException("no pass came");
        }

        public void Dispose()
        {
            Loop.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            Loop.Dispose();
            Host.Dispose();
            _metrics.Dispose();
            Directory.Delete(_root, true);
        }
    }

    // A host whose stop a test signals, as systemd's SIGTERM does before the service's stop token.
    public sealed class Lifetime : IHostApplicationLifetime, IDisposable
    {
        readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted => default;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => default;

        public void StopApplication()
        {
            _stopping.Cancel();
        }

        public void Dispose()
        {
            _stopping.Dispose();
        }
    }
}
