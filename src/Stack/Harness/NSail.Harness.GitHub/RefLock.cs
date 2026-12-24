// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using NSail.Harness.Locks;

namespace NSail.Harness.GitHub;

// One story, one job at a time, across every harness: `refs/locks/{key}-{n}` is created through the
// API, and GitHub creates a ref atomically — the second creator gets 422 and stands down. The ref
// points at an annotated tag whose message is the holder. A renewal or a release writes only while the
// ref still points at the tag it read (`updateRefs` with its `beforeOid`): a lock another harness swept
// and took in between is left as that harness wrote it.
public sealed class RefLock(GitHubClient gh, string repo, string key, string defaultBranch) : IStoryLock
{
    string Name(int story)
    {
        return Name(story.ToString(CultureInfo.InvariantCulture));
    }

    string Name(string what)
    {
        return $"locks/{key}-{what}";
    }

    public Task<bool> TryAcquire(int story, LockHolder holder, CancellationToken ct = default)
    {
        return TryAcquire(story.ToString(CultureInfo.InvariantCulture), holder, ct);
    }

    public async Task<bool> TryAcquire(string story, LockHolder holder, CancellationToken ct = default)
    {
        var tag = await TagOf(story, holder, ct);
        try
        {
            await gh.Send(HttpMethod.Post, $"repos/{repo}/git/refs", new { @ref = $"refs/{Name(story)}", sha = tag }, ct);
            return true;
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.UnprocessableEntity)
        {
            return false;
        }
    }

    // A new tag whose message is the holder, on the default branch's head: its sha.
    async Task<string?> TagOf(string story, LockHolder holder, CancellationToken ct)
    {
        var main = await gh.Get($"repos/{repo}/git/ref/heads/{defaultBranch}", ct);
        var tag = await gh.Send(HttpMethod.Post, $"repos/{repo}/git/tags", new
        {
            tag = $"lock-{key}-{story}",
            message = JsonSerializer.Serialize(holder),
            @object = main.GetProperty("object").GetProperty("sha").GetString(),
            type = "commit",
        }, ct);
        return tag.GetProperty("sha").GetString();
    }

    public Task<bool> Renew(int story, LockHolder owner, CancellationToken ct = default)
    {
        return Renew(story.ToString(CultureInfo.InvariantCulture), owner, ct);
    }

    // The ref is moved to a new tag, never created: a lock a sweep deleted is not taken back. A tag is
    // no commit, so the move is forced.
    public async Task<bool> Renew(string story, LockHolder owner, CancellationToken ct = default)
    {
        try
        {
            if (await Read(story, ct) is not { } read || !read.Holder.Is(owner)) return false;
            var tag = await TagOf(story, owner, ct);
            return await Move(story, read.Tag, tag ?? "", ct);
        }
        catch (GitHubException e) when (e.HttpStatus is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
        {
            return false;
        }
    }

    public async Task<LockHolder?> Holder(int story, CancellationToken ct = default)
    {
        return (await Read(story.ToString(CultureInfo.InvariantCulture), ct))?.Holder;
    }

    public Task<bool> Release(int story, LockHolder owner, CancellationToken ct = default)
    {
        return Release(story.ToString(CultureInfo.InvariantCulture), owner, ct);
    }

    // The tag the lock points at and its holder; null when there is no lock.
    async Task<(string Tag, LockHolder Holder)?> Read(string story, CancellationToken ct)
    {
        try
        {
            var r = await gh.Get($"repos/{repo}/git/ref/{Name(story)}", ct);
            var obj = r.GetProperty("object");
            return (obj.GetProperty("sha").GetString() ?? "", await HolderAt(obj, ct));
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    const string Gone = "0000000000000000000000000000000000000000";

    const string UpdateRefs = """
        mutation UpdateRefs($r: ID!, $u: [RefUpdate!]!) { updateRefs(input: {repositoryId: $r, refUpdates: $u}) { clientMutationId } }
        """;

    // `updateRefs` is in GitHub's "Update refs" schema preview: without its media type the mutation is not
    // in the schema the query is checked against.
    const string UpdateRefsPreview = "application/vnd.github.update-refs-preview+json";

    string? _repositoryId;

    // The ref moved from `before` to `after` (deleted when `after` is Gone), only while it still points at
    // `before`. False when it no longer did: GitHub refuses the update with a GraphQL error, and the ref
    // read again shows it moved. Any other refusal leaves the ref where it was read and is thrown as the
    // provider's failure (Unavailable): a renewal keeps its job and a sweep leaves the lock for the next
    // pass, as on a 5xx, rather than a live job lost or a pass failed.
    async Task<bool> Move(string story, string before, string after, CancellationToken ct)
    {
        _repositoryId ??= (await gh.Get($"repos/{repo}", ct)).GetProperty("node_id").GetString();
        try
        {
            await gh.GraphQl(UpdateRefs, new { r = _repositoryId, u = new[] { new { name = $"refs/{Name(story)}", beforeOid = before, afterOid = after, force = true } } }, ct, UpdateRefsPreview);
            return true;
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.OK && !e.Unavailable && e.RetryAfter is null)
        {
            if (await TagAt(story, ct) != before) return false;
            throw new GitHubException(e.HttpStatus, e.Message, e.RateLimitRemaining) { Unavailable = true, Answered = e.Answered };
        }
    }

    // The tag the lock points at, without its holder; null when there is no lock.
    async Task<string?> TagAt(string story, CancellationToken ct)
    {
        try
        {
            return (await gh.Get($"repos/{repo}/git/ref/{Name(story)}", ct)).GetProperty("object").GetProperty("sha").GetString();
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    // The locks that are no story's: every ref under the key whose name is not a number.
    public async Task<IReadOnlyDictionary<string, LockHolder>> Named(CancellationToken ct = default)
    {
        var named = new Dictionary<string, LockHolder>();
        List<JsonElement> refs;
        try
        {
            refs = await gh.GetAll($"repos/{repo}/git/matching-refs/locks/{key}-", ct: ct);
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return named;
        }
        foreach (var r in refs)
        {
            var name = r.GetProperty("ref").GetString() ?? "";
            var prefix = $"refs/locks/{key}-";
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || int.TryParse(name[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
            named[name[prefix.Length..]] = await HolderAt(r.GetProperty("object"), ct);
        }
        return named;
    }

    public async Task<bool> Release(string story, LockHolder owner, CancellationToken ct = default)
    {
        try
        {
            if (await Read(story, ct) is not { } read || !read.Holder.Is(owner)) return false;
            return await Move(story, read.Tag, Gone, ct);
        }
        catch (GitHubException e) when (e.HttpStatus is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
        {
            return false;
        }
    }

    // A tag never changes once written, so its holder is read once per tag. Each renewal writes a new tag:
    // the map grows by one small entry per running job and beat for the life of the process.
    static readonly ConcurrentDictionary<string, LockHolder> HolderByTag = new();

    public async Task<IReadOnlyDictionary<int, string>> Holders(CancellationToken ct = default)
    {
        var holders = new Dictionary<int, string>();
        List<JsonElement> refs;
        try
        {
            refs = await gh.GetAll($"repos/{repo}/git/matching-refs/locks/{key}-", ct: ct);
        }
        catch (GitHubException e) when (e.HttpStatus == HttpStatusCode.NotFound)
        {
            return holders;
        }
        foreach (var r in refs)
        {
            var name = r.GetProperty("ref").GetString() ?? "";
            var prefix = $"refs/locks/{key}-";
            if (!name.StartsWith(prefix, StringComparison.Ordinal) || !int.TryParse(name[prefix.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n)) continue;
            holders[n] = (await HolderAt(r.GetProperty("object"), ct)).Machine;
        }
        return holders;
    }

    async Task<LockHolder> HolderAt(JsonElement obj, CancellationToken ct)
    {
        var sha = obj.GetProperty("sha").GetString() ?? "";
        if (obj.GetProperty("type").GetString() != "tag") return Unknown;
        if (HolderByTag.TryGetValue(sha, out var known)) return known;
        var tag = await gh.Get($"repos/{repo}/git/tags/{sha}", ct);
        return HolderByTag[sha] = Parse(tag.GetProperty("message").GetString());
    }

    static readonly LockHolder Unknown = new("?", "?", "?", DateTimeOffset.MinValue);

    internal static LockHolder Parse(string? message)
    {
        try
        {
            return JsonSerializer.Deserialize<LockHolder>(message ?? "") ?? Unknown;
        }
        catch (JsonException)
        {
            return Unknown;
        }
    }
}
