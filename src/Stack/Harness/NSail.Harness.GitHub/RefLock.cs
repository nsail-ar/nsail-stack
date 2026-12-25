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
// points at an annotated tag whose message is the holder; a commit's message is read the same way. A
// renewal or a release reads the ref again right before its write, and a lock another harness swept and
// took since the first read is left as that harness wrote it. The write itself is REST's, unconditional:
// `updateRefs`, which takes a beforeOid, moves and deletes only a ref that points at a commit («Invalid
// object type tag, expected commit»).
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
            if (await TagAt(story, ct) != read.Tag) return false;
            await gh.Send(HttpMethod.Patch, $"repos/{repo}/git/refs/{Name(story)}", new { sha = tag, force = true }, ct);
            return true;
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
            if (await TagAt(story, ct) != read.Tag) return false;
            await gh.Send(HttpMethod.Delete, $"repos/{repo}/git/refs/{Name(story)}", ct: ct);
            return true;
        }
        catch (GitHubException e) when (e.HttpStatus is HttpStatusCode.NotFound or HttpStatusCode.UnprocessableEntity)
        {
            return false;
        }
    }

    // A tag never changes once written, so its holder is read once per tag. Each renewal writes a new tag:
    // the map grows by one small entry per running job and beat for the life of the process.
    static readonly ConcurrentDictionary<string, LockHolder> HolderByTag = new();

    public async Task<IReadOnlyDictionary<int, LockHolder>> Holders(CancellationToken ct = default)
    {
        var holders = new Dictionary<int, LockHolder>();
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
            holders[n] = await HolderAt(r.GetProperty("object"), ct);
        }
        return holders;
    }

    async Task<LockHolder> HolderAt(JsonElement obj, CancellationToken ct)
    {
        var sha = obj.GetProperty("sha").GetString() ?? "";
        var type = obj.GetProperty("type").GetString();
        if (type is not ("tag" or "commit")) return Unknown;
        if (HolderByTag.TryGetValue(sha, out var known)) return known;
        var tag = await gh.Get($"repos/{repo}/git/{type}s/{sha}", ct);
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
