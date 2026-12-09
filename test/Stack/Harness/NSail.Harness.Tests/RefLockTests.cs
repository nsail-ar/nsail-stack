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

    [Fact]
    public async Task ReleaseLeavesALockAnotherHolderTook()
    {
        var other = Mine with { Instance = "bbbb" };
        var fake = new Fake(r => r.Method == HttpMethod.Delete ? (HttpStatusCode.NoContent, "") :
            r.RequestUri!.AbsolutePath.Contains("/git/ref/") ? (HttpStatusCode.OK, """{"object":{"sha":"t1","type":"tag"}}""") : (HttpStatusCode.OK, Tag(other)));

        await Lock(fake).Release(7, Mine);

        Assert.DoesNotContain(fake.Calls, c => c.StartsWith("DELETE"));
    }

    [Fact]
    public async Task ReleaseDeletesTheCallersOwnLock()
    {
        var fake = new Fake(r => r.Method == HttpMethod.Delete ? (HttpStatusCode.NoContent, "") :
            r.RequestUri!.AbsolutePath.Contains("/git/ref/") ? (HttpStatusCode.OK, """{"object":{"sha":"t2","type":"tag"}}""") : (HttpStatusCode.OK, Tag(Mine)));

        await Lock(fake).Release(7, Mine);

        Assert.Contains(fake.Calls, c => c.StartsWith("DELETE") && c.Contains("locks/app-7"));
    }

    [Fact]
    public async Task ReleaseWhoseHolderReadIsRefusedOnceStillDeletesTheLock()
    {
        var refused = false;
        var fake = new Fake(r =>
        {
            if (r.Method == HttpMethod.Delete) return (HttpStatusCode.NoContent, "");
            if (!refused && r.RequestUri!.AbsolutePath.Contains("/git/ref/"))
            {
                refused = true;
                return (HttpStatusCode.Unauthorized, """{"message":"Bad credentials","status":"401"}""");
            }
            return r.RequestUri!.AbsolutePath.Contains("/git/ref/") ? (HttpStatusCode.OK, """{"object":{"sha":"t5","type":"tag"}}""") : (HttpStatusCode.OK, Tag(Mine));
        });

        Assert.True(await Lock(fake).Release(7, Mine));

        Assert.Equal(2, fake.Calls.Count(c => c.StartsWith("GET") && c.Contains("/git/ref/locks/app-7")));
        Assert.Single(fake.Calls, c => c.StartsWith("DELETE") && c.Contains("locks/app-7"));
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
        var taken = Mine with { At = now.AddHours(-6) };
        var bodies = new List<string>();
        var fake = new Fake(r =>
        {
            if (r.Content is not null) bodies.Add(r.Content.ReadAsStringAsync().GetAwaiter().GetResult());
            var path = r.RequestUri!.AbsolutePath;
            if (r.Method == HttpMethod.Patch) return (HttpStatusCode.OK, "{}");
            if (r.Method == HttpMethod.Post) return (HttpStatusCode.Created, """{"sha":"t21"}""");
            if (path.Contains("/git/ref/heads/")) return (HttpStatusCode.OK, """{"object":{"sha":"abc"}}""");
            if (path.Contains("/git/ref/")) return (HttpStatusCode.OK, """{"object":{"sha":"t20","type":"tag"}}""");
            return (HttpStatusCode.OK, Tag(taken));
        });

        Assert.True(await Lock(fake).Renew(7, Mine with { At = now }));

        Assert.Single(fake.Calls, c => c == "PATCH /repos/o/r/git/refs/locks/app-7");
        Assert.DoesNotContain(fake.Calls, c => c == "POST /repos/o/r/git/refs");
        var tag = JsonDocument.Parse(bodies[0]).RootElement;
        Assert.Equal(Mine with { At = now }, RefLock.Parse(tag.GetProperty("message").GetString()));
        var moved = JsonDocument.Parse(bodies[1]).RootElement;
        Assert.Equal("t21", moved.GetProperty("sha").GetString());
        Assert.True(moved.GetProperty("force").GetBoolean());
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
