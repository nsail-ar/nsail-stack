// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using System.Text.Json;
using NSail.Harness.GitHub;
using NSail.Harness.Locks;

namespace NSail.Harness.Tests;

public class RefLockTests
{
    sealed class Fake(Func<HttpRequestMessage, (HttpStatusCode, string)> answer) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add($"{request.Method} {request.RequestUri!.PathAndQuery}");
            var (status, body) = answer(request);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    static RefLock Lock(Fake fake, string branch = "trunk")
    {
        return new RefLock(new GitHubClient(new HttpClient(fake) { BaseAddress = new Uri("https://api.github.com/") }) { Delay = (_, _) => Task.CompletedTask }, "o/r", "app", branch);
    }

    static string Tag(LockHolder h)
    {
        return JsonSerializer.Serialize(new { message = JsonSerializer.Serialize(h) });
    }

    static readonly LockHolder Mine = new("box", "job1", "Dev", DateTimeOffset.UtcNow, "aaaa");

    internal const string UpdateRefsPreview = "application/vnd.github.update-refs-preview+json";

    // GitHub's answer to `updateRefs` sent without its schema preview's media type.
    internal const string NotInTheSchema = """{"errors":[{"path":["mutation UpdateRefs","updateRefs"],"extensions":{"code":"undefinedField","typeName":"Mutation","fieldName":"updateRefs"},"message":"Field 'updateRefs' doesn't exist on type 'Mutation'"}]}""";

    // GitHub as one lock ref: its tags, a REST write taken as GitHub takes it (unconditional), and
    // `updateRefs`, known only under its preview's media type and refused with a GraphQL error when its
    // beforeOid is not where the ref points. Tag shas
    // are this model's own: RefLock keeps a tag's holder for the process.
    sealed class Refs
    {
        readonly string _prefix = Guid.NewGuid().ToString("N")[..8];
        readonly Dictionary<string, LockHolder> _tags = [];
        int _written;

        public string? At { get; set; }

        // Runs once, after the first read of the lock's ref has been answered.
        public Action<Refs>? AfterRead { get; set; }

        public List<JsonElement> Updates { get; } = [];

        public string Tag(LockHolder holder)
        {
            var sha = $"{_prefix}{++_written}";
            _tags[sha] = holder;
            return sha;
        }

        public LockHolder HolderAt(string sha)
        {
            return _tags[sha];
        }

        public (HttpStatusCode, string) Answer(HttpRequestMessage r)
        {
            var path = r.RequestUri!.AbsolutePath;
            var body = r.Content?.ReadAsStringAsync().GetAwaiter().GetResult();
            if (r.Method == HttpMethod.Get && path.Contains("/git/ref/heads/")) return (HttpStatusCode.OK, """{"object":{"sha":"abc"}}""");
            if (r.Method == HttpMethod.Get && path.Contains("/git/ref/locks/"))
            {
                var answer = At is null ? (HttpStatusCode.NotFound, """{"message":"Not Found"}""") : (HttpStatusCode.OK, JsonSerializer.Serialize(new { @object = new { sha = At, type = "tag" } }));
                var then = AfterRead;
                AfterRead = null;
                then?.Invoke(this);
                return answer;
            }
            if (r.Method == HttpMethod.Get && path.Contains("/git/tags/")) return (HttpStatusCode.OK, RefLockTests.Tag(_tags[path.Split('/')[^1]]));
            if (r.Method == HttpMethod.Get && path == "/repos/o/r") return (HttpStatusCode.OK, """{"node_id":"R_1"}""");
            if (r.Method == HttpMethod.Post && path.EndsWith("/git/tags"))
            {
                var holder = RefLock.Parse(JsonDocument.Parse(body!).RootElement.GetProperty("message").GetString());
                return (HttpStatusCode.Created, JsonSerializer.Serialize(new { sha = Tag(holder) }));
            }
            if (r.Method == HttpMethod.Patch && path.Contains("/git/refs/locks/"))
            {
                At = JsonDocument.Parse(body!).RootElement.GetProperty("sha").GetString();
                return (HttpStatusCode.OK, "{}");
            }
            if (r.Method == HttpMethod.Delete && path.Contains("/git/refs/locks/"))
            {
                At = null;
                return (HttpStatusCode.NoContent, "");
            }
            if (r.Method == HttpMethod.Post && path == "/graphql")
            {
                if (!r.Headers.Accept.Any(a => a.MediaType == UpdateRefsPreview)) return (HttpStatusCode.OK, NotInTheSchema);
                var update = JsonDocument.Parse(body!).RootElement.GetProperty("variables").GetProperty("u")[0].Clone();
                Updates.Add(update);
                if (update.GetProperty("beforeOid").GetString() != At) return (HttpStatusCode.OK, """{"data":{"updateRefs":null},"errors":[{"type":"UNPROCESSABLE","message":"reference moved"}]}""");
                var after = update.GetProperty("afterOid").GetString();
                At = after == new string('0', 40) ? null : after;
                return (HttpStatusCode.OK, """{"data":{"updateRefs":{"clientMutationId":null}}}""");
            }
            throw new InvalidOperationException($"no answer for {r.Method} {path}");
        }
    }

    static readonly LockHolder Other = new("far", "job9", "Dev", DateTimeOffset.UtcNow, "zzzz");

    // job1 reads its own lock; before its write, another harness sweeps it and takes the story.
    static Refs TakenAfterTheRead()
    {
        var refs = new Refs();
        refs.At = refs.Tag(Mine);
        refs.AfterRead = r => r.At = r.Tag(Other);
        return refs;
    }

    [Fact]
    public async Task RenewOfALockThatChangedHandsAfterItsReadWritesNothing()
    {
        var refs = TakenAfterTheRead();

        Assert.False(await Lock(new Fake(refs.Answer)).Renew(7, Mine));

        Assert.Equal(Other, refs.HolderAt(refs.At!));
    }

    [Fact]
    public async Task ReleaseOfALockThatChangedHandsAfterItsReadDeletesNothing()
    {
        var refs = TakenAfterTheRead();

        Assert.False(await Lock(new Fake(refs.Answer)).Release(7, Mine));

        Assert.Equal(Other, refs.HolderAt(refs.At!));
    }

    [Fact]
    public async Task ReleaseOfACutLockThatChangedHandsAfterItsReadDeletesNothing()
    {
        var refs = TakenAfterTheRead();
        var fake = new Fake(refs.Answer);

        Assert.False(await Lock(fake).Release("release-acme", Mine));

        Assert.Equal(Other, refs.HolderAt(refs.At!));
        Assert.Contains(fake.Calls, c => c == "GET /repos/o/r/git/ref/locks/app-release-acme");
    }

    [Fact]
    public async Task RenewOfACutLockThatChangedHandsAfterItsReadWritesNothing()
    {
        var refs = TakenAfterTheRead();

        Assert.False(await Lock(new Fake(refs.Answer)).Renew("release-acme", Mine));

        Assert.Equal(Other, refs.HolderAt(refs.At!));
    }

    // A refusal that is no move of the lock is no answer about who holds it: it is thrown as the
    // provider's failure, so a renewal leaves the job running and a sweep leaves the lock for the next pass.
    [Fact]
    public async Task AnUpdateRefusedWhileTheLockStaysWhereItWasReadIsThrownAsTheProvidersFailure()
    {
        var refs = new Refs();
        refs.At = refs.Tag(Mine);
        var fake = new Fake(r => r.RequestUri!.AbsolutePath == "/graphql"
            ? (HttpStatusCode.OK, """{"data":{"updateRefs":null},"errors":[{"type":"FORBIDDEN","message":"Resource not accessible by integration"}]}""")
            : refs.Answer(r));

        var e = await Assert.ThrowsAsync<GitHubException>(() => Lock(fake).Release(7, Mine));

        Assert.True(e.Unavailable);
        Assert.Equal(Mine, refs.HolderAt(refs.At!));
        Assert.Equal(["GET /repos/o/r/git/ref/locks/app-7", $"GET /repos/o/r/git/tags/{refs.At}", "GET /repos/o/r", "POST /graphql", "GET /repos/o/r/git/ref/locks/app-7"], fake.Calls);
    }

    // The preview's media type rides on the mutation alone, in place of the client's: no read carries it.
    [Fact]
    public async Task OnlyTheUpdateCarriesThePreviewsMediaType()
    {
        var refs = new Refs();
        refs.At = refs.Tag(Mine);
        var accepts = new List<string>();
        var fake = new Fake(r =>
        {
            accepts.Add($"{r.Method} {r.RequestUri!.AbsolutePath} {r.Headers.Accept}");
            return refs.Answer(r);
        });
        using var http = new HttpClient(fake);
        GitHubClient.Configure(http, "t");
        var gh = new GitHubClient(http) { Delay = (_, _) => Task.CompletedTask };

        Assert.True(await new RefLock(gh, "o/r", "app", "trunk").Release(7, Mine));

        Assert.Equal($"POST /graphql {UpdateRefsPreview}", Assert.Single(accepts, a => a.Contains("preview", StringComparison.Ordinal)));
        Assert.All(accepts.Where(a => a.StartsWith("GET", StringComparison.Ordinal)), a => Assert.EndsWith(" application/vnd.github+json", a));
    }

    [Fact]
    public async Task ReleaseLeavesALockAnotherHolderTook()
    {
        var other = Mine with { Instance = "bbbb" };
        var fake = new Fake(r => r.Method == HttpMethod.Delete ? (HttpStatusCode.NoContent, "") :
            r.RequestUri!.AbsolutePath.Contains("/git/ref/") ? (HttpStatusCode.OK, """{"object":{"sha":"t1","type":"tag"}}""") : (HttpStatusCode.OK, Tag(other)));

        Assert.False(await Lock(fake).Release(7, Mine));

        Assert.DoesNotContain(fake.Calls, c => !c.StartsWith("GET", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReleaseDeletesTheCallersOwnLock()
    {
        var refs = new Refs();
        var read = refs.At = refs.Tag(Mine);

        Assert.True(await Lock(new Fake(refs.Answer)).Release(7, Mine));

        Assert.Null(refs.At);
        var update = Assert.Single(refs.Updates);
        Assert.Equal("refs/locks/app-7", update.GetProperty("name").GetString());
        Assert.Equal(read, update.GetProperty("beforeOid").GetString());
    }

    [Fact]
    public async Task ReleaseWhoseHolderReadIsRefusedOnceStillDeletesTheLock()
    {
        var refs = new Refs();
        refs.At = refs.Tag(Mine);
        var refused = false;
        var fake = new Fake(r =>
        {
            if (!refused && r.RequestUri!.AbsolutePath.Contains("/git/ref/"))
            {
                refused = true;
                return (HttpStatusCode.Unauthorized, """{"message":"Bad credentials","status":"401"}""");
            }
            return refs.Answer(r);
        });

        Assert.True(await Lock(fake).Release(7, Mine));

        Assert.Equal(2, fake.Calls.Count(c => c.StartsWith("GET") && c.Contains("/git/ref/locks/app-7")));
        Assert.Single(refs.Updates);
        Assert.Null(refs.At);
    }

    [Fact]
    public async Task ReleaseOfALockAlreadyGoneIsFalseAfterOneRead()
    {
        var fake = new Fake(_ => (HttpStatusCode.NotFound, """{"message":"Not Found"}"""));

        Assert.False(await Lock(fake).Release(7, Mine));

        Assert.Single(fake.Calls);
    }

    [Fact]
    public async Task AcquireReadsTheConfiguredBranch()
    {
        var fake = new Fake(r => (HttpStatusCode.OK, """{"object":{"sha":"abc"},"sha":"t"}"""));

        await Lock(fake).TryAcquire(7, Mine);

        Assert.Contains(fake.Calls, c => c.Contains("/git/ref/heads/trunk"));
    }

    [Fact]
    public async Task HoldersListsOnlyTheExactKey()
    {
        var refs = """[{"ref":"refs/locks/app-7","object":{"sha":"t3","type":"tag"}},{"ref":"refs/locks/app-web-9","object":{"sha":"t4","type":"tag"}}]""";
        var fake = new Fake(r => r.RequestUri!.AbsolutePath.Contains("matching-refs") ? (HttpStatusCode.OK, refs) : (HttpStatusCode.OK, Tag(Mine)));

        var holders = await Lock(fake).Holders();

        Assert.Equal([7], holders.Keys);
    }

    // A running job's renewal: the ref moves to a new tag whose holder is the same job, shown alive now.
    [Fact]
    public async Task RenewMovesTheCallersLockToANewTagShownAliveNow()
    {
        var now = DateTimeOffset.UtcNow;
        var refs = new Refs();
        var read = refs.At = refs.Tag(Mine with { At = now.AddHours(-6) });
        var fake = new Fake(refs.Answer);

        Assert.True(await Lock(fake).Renew(7, Mine with { At = now }));

        Assert.NotEqual(read, refs.At);
        Assert.Equal(Mine with { At = now }, refs.HolderAt(refs.At!));
        Assert.DoesNotContain(fake.Calls, c => c == "POST /repos/o/r/git/refs");
        var update = Assert.Single(refs.Updates);
        Assert.Equal(read, update.GetProperty("beforeOid").GetString());
        Assert.True(update.GetProperty("force").GetBoolean());
    }

    [Fact]
    public async Task RenewLeavesALockAnotherHolderTook()
    {
        var other = Mine with { Job = "job2" };
        var fake = new Fake(r => r.RequestUri!.AbsolutePath.Contains("/git/ref/") ? (HttpStatusCode.OK, """{"object":{"sha":"t22","type":"tag"}}""") : (HttpStatusCode.OK, Tag(other)));

        Assert.False(await Lock(fake).Renew(7, Mine));

        Assert.DoesNotContain(fake.Calls, c => !c.StartsWith("GET", StringComparison.Ordinal));
    }

    // A lock a sweep deleted stays deleted: a renewal never takes it back.
    [Fact]
    public async Task RenewOfALockGoneIsFalseAndWritesNothing()
    {
        var fake = new Fake(_ => (HttpStatusCode.NotFound, """{"message":"Not Found"}"""));

        Assert.False(await Lock(fake).Renew(7, Mine));

        Assert.Single(fake.Calls);
    }
}
