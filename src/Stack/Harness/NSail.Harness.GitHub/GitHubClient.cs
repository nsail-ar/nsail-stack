// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NSail.Harness.GitHub;

// REST and GraphQL over one HttpClient. Every read either answers whole or throws:
// a half read must never reach the planner as an empty queue.
public sealed partial class GitHubClient(HttpClient http, GitHubToken? token = null)
{
    // A limit's wait is honoured up to this; a longer one is thrown to the caller, whose pass backs off.
    static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);
    const int Attempts = 3;
    static readonly TimeSpan RefusedWait = TimeSpan.FromSeconds(1);

    internal Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = (span, ct) => Task.Delay(span, ct);
    internal GitHubToken? Token => _token;

    // A file takes longer than a call's own timeout allows: the uploads go through a client of their
    // own, configured as this one with UploadTimeout. With none, through this one.
    internal HttpClient? Uploads { get; init; }
    public static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(10);

    // Reads the token again from the setting it came from; null when that holds none now.
    internal Func<GitHubToken?>? Reread { get; init; }

    volatile GitHubToken? _token = token;

    public static void Configure(HttpClient http, string token)
    {
        http.BaseAddress = new Uri("https://api.github.com/");
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("harness");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        http.DefaultRequestHeaders.Add("X-GitHub-Api-Version", "2022-11-28");
        http.Timeout = TimeSpan.FromSeconds(60);
    }

    // A connection idle across the wait between passes is closed by the far end (in WSL, at the NAT)
    // while the pool still holds it, and the next pass's first call reads "response ended prematurely":
    // the pool lets go of idle connections before the shortest wait does. A connection attempt that
    // never opens is abandoned well within the client's timeout and fails its request as a timeout:
    // left unbounded, the pool keeps it after the request's timeout and the resend queues behind it.
    internal static SocketsHttpHandler Handler()
    {
        return new SocketsHttpHandler { PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15), ConnectTimeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<JsonElement> Get(string path, CancellationToken ct = default)
    {
        return (await GetKept(path, conditional: true, ct)).Body;
    }

    // A plain-text answer, a job's log: its redirect to the signed address is followed.
    public async Task<string> GetText(string path, CancellationToken ct = default)
    {
        using var response = await Dispatch(() => new HttpRequestMessage(HttpMethod.Get, path), reads: true, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new GitHubException(response.StatusCode, $"{(int)response.StatusCode} GET {path}: {Truncate(text)}{Refused(response)}", RateLimitRemaining(response), Limit(response, text));
        }
        return text;
    }

    // Follows the Link header; `select` picks the array out of each page (the page itself
    // when it is an array, `workflow_runs` or `runners` when it is wrapped). A next link left at
    // `maxPages` throws: a prefix is never returned as the whole.
    public async Task<List<JsonElement>> GetAll(string path, Func<JsonElement, JsonElement>? select = null, int maxPages = 20, CancellationToken ct = default)
    {
        var all = new List<JsonElement>();
        string? next = path;
        for (var page = 0; next is not null && page < maxPages; page++)
        {
            var (body, link, kept) = await GetKept(next, conditional: true, ct);
            var items = select is null ? body : select(body);
            // A full page kept without a next link was the last only when it was read: items appended behind
            // it leave its answer, and its 304, unchanged, so it is read again without its ETag.
            if (kept && link is null && items.GetArrayLength() >= PerPage(next))
            {
                (body, link, _) = await GetKept(next, conditional: false, ct);
                items = select is null ? body : select(body);
            }
            all.AddRange(items.EnumerateArray());
            next = link;
        }
        if (next is not null)
        {
            throw new GitHubPageLimitException(path, maxPages);
        }
        return all;
    }

    // A read's last answer, by its address, while its ETag stands: sent back as If-None-Match, an
    // unchanged answer comes back 304, which GitHub does not count against the token's rate limit.
    // Every pass reads the same board, so this is what keeps an idle harness inside its quota.
    const int KeptReads = 512;
    readonly ConcurrentDictionary<string, Kept> _kept = new();

    sealed record Kept(string ETag, JsonElement Body, string? Next);

    async Task<(JsonElement Body, string? Next, bool Kept)> GetKept(string path, bool conditional, CancellationToken ct)
    {
        var kept = conditional ? _kept.GetValueOrDefault(path) : null;
        using var response = await Dispatch(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (kept is not null) request.Headers.TryAddWithoutValidation("If-None-Match", kept.ETag);
            return request;
        }, reads: true, ct);
        if (response.StatusCode == HttpStatusCode.NotModified && kept is not null) return (kept.Body, kept.Next, true);
        var body = await Read(response, ct);
        var next = NextLink(response);
        if (response.Headers.ETag is { } etag)
        {
            if (_kept.Count >= KeptReads) _kept.Clear();
            _kept[path] = new Kept(etag.ToString(), body, next);
        }
        return (body, next, false);
    }

    static int PerPage(string path)
    {
        var match = PerPageParameter().Match(path);
        return match.Success && int.TryParse(match.Groups[1].Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var size) ? size : 30;
    }

    public async Task<JsonElement> GraphQl(string query, object? variables = null, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new { query, variables });
        using var response = await Dispatch(() => new HttpRequestMessage(HttpMethod.Post, "graphql") { Content = new StringContent(payload, Encoding.UTF8, "application/json") }, !query.TrimStart().StartsWith("mutation", StringComparison.Ordinal), ct, malformed: text => GraphQlAnswer(text) is not { } answer || GraphQlFailures.CutOnTime(answer));
        if (!response.IsSuccessStatusCode)
        {
            await Read(response, ct);
        }
        var text = await response.Content.ReadAsStringAsync(ct);
        if (GraphQlAnswer(text) is not { } body)
        {
            throw new GitHubException(response.StatusCode, $"{(int)response.StatusCode} POST /graphql: not a GraphQL answer: {Truncate(text)}", RateLimitRemaining(response)) { Answered = GraphQlFailures.NotAnAnswer };
        }
        if (body.TryGetProperty("errors", out var errors) && errors.GetArrayLength() > 0)
        {
            var first = errors[0];
            throw new GitHubException(HttpStatusCode.OK, $"GraphQL: {first.GetProperty("message").GetString()}",
                retryAfter: GraphQlFailures.Limited(first) ? LimitWait(response) ?? TimeSpan.Zero : null)
            {
                Answered = GraphQlFailures.Errors(first),
                Unavailable = GraphQlFailures.Unavailable(first),
            };
        }
        return body.GetProperty("data");
    }

    // A JSON object whose `errors`, when it carries them, is a list of objects with a message; null for any other body.
    static JsonElement? GraphQlAnswer(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        JsonElement body;
        try
        {
            using var doc = JsonDocument.Parse(text);
            body = doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
        if (body.ValueKind != JsonValueKind.Object) return null;
        if (body.TryGetProperty("errors", out var errors)
            && (errors.ValueKind != JsonValueKind.Array || errors.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("message", out var m) || m.ValueKind != JsonValueKind.String)))
        {
            return null;
        }
        return body;
    }

    public async Task<JsonElement> Send(HttpMethod method, string path, object? body = null, CancellationToken ct = default)
    {
        var json = body is null ? null : JsonSerializer.Serialize(body);
        using var response = await Dispatch(() => new HttpRequestMessage(method, path) { Content = json is null ? null : new StringContent(json, Encoding.UTF8, "application/json") }, reads: false, ct);
        return await Read(response, ct);
    }

    // A file's bytes to an absolute upload address (uploads.github.com), its JSON answer back. A write:
    // the file is held whole, as a send that is refused takes the stream with it.
    public async Task<JsonElement> Upload(string address, Stream content, string contentType, CancellationToken ct = default)
    {
        using var held = new MemoryStream();
        await content.CopyToAsync(held, ct);
        using var response = await Dispatch(() =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, address) { Content = new ByteArrayContent(held.GetBuffer(), 0, (int)held.Length) };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            return request;
        }, reads: false, ct, via: Uploads);
        return await Read(response, ct);
    }

    // A rate-limited answer (403/429 with a wait) is waited out once and sent again: the limit is shared
    // with every job and lane on the token, so a second refusal is thrown. A 401 is sent again once, a
    // write too: GitHub answers "Bad credentials" now and then to the token every call before and after
    // it is served with, and refuses an unauthenticated request before acting on it. The resend carries the
    // token read again from its setting, which a rotation may have changed. A 5xx is sent again,
    // a few times, only when the call reads (a GET, a GraphQL query), and so is a 2xx whose body
    // `malformed` refuses and a connection lost before the answer arrived whole. A read nothing answered
    // within the client's timeout, or whose connection did not open, is sent once more, at once: each costs
    // the whole timeout, or the handler's connect timeout, and the resend opens a connection of its own. What still
    // fails is returned for its caller to throw.
    async Task<HttpResponseMessage> Dispatch(Func<HttpRequestMessage> build, bool reads, CancellationToken ct, Func<string, bool>? malformed = null, HttpClient? via = null)
    {
        var waitedLimit = false;
        var resentRefused = false;
        var resentTimeout = false;
        for (var attempt = 1; ; attempt++)
        {
            using var request = build();
            HttpResponseMessage response;
            try
            {
                response = await SendOnce(request, ct, via);
            }
            catch (ProviderTransportException) when (reads && attempt < Attempts)
            {
                await Delay(TimeSpan.FromSeconds(attempt), ct);
                continue;
            }
            catch (ProviderTimeoutException) when (reads && !resentTimeout)
            {
                resentTimeout = true;
                continue;
            }
            TimeSpan? wait = null;
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                wait = waitedLimit ? null : LimitWait(response);
                waitedLimit = wait is not null;
            }
            else if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                wait = resentRefused ? null : RefusedWait;
                resentRefused = true;
            }
            else if (reads && attempt < Attempts && ((int)response.StatusCode >= 500
                || (response.IsSuccessStatusCode && malformed is not null && malformed(await response.Content.ReadAsStringAsync(ct)))))
            {
                wait = TimeSpan.FromSeconds(attempt);
            }
            if (wait is not { } span || span > MaxWait) return response;
            var refused = response.StatusCode == HttpStatusCode.Unauthorized;
            response.Dispose();
            await Delay(span, ct);
            if (refused && ReadAgain() is { } read) _token = read;
        }
    }

    // A setting that cannot be read (a file being replaced) leaves the token as it was, for GitHub to refuse.
    GitHubToken? ReadAgain()
    {
        try
        {
            return Reread?.Invoke();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    // The client's timeout cancels the call as the caller's stop does; only the caller's is a stop. The
    // answer's body is read here, buffered by SendAsync, so a connection cut mid-body fails here too.
    async Task<HttpResponseMessage> SendOnce(HttpRequestMessage request, CancellationToken ct, HttpClient? via = null)
    {
        if (_token is { } current) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", current.Value);
        try
        {
            return await (via ?? http).SendAsync(request, ct);
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            throw new ProviderTimeoutException($"timed out {Call(request)}: {e.Message}", e);
        }
        catch (HttpRequestException e) when (!ct.IsCancellationRequested)
        {
            throw new ProviderTransportException($"connection lost {Call(request)}: {e.Message}", e);
        }
    }

    string Call(HttpRequestMessage request)
    {
        var address = request.RequestUri is { IsAbsoluteUri: false } relative && http.BaseAddress is { } root ? new Uri(root, relative) : request.RequestUri;
        return $"{request.Method} {address?.PathAndQuery}";
    }

    // The wait a limited answer asks for: Retry-After, else the reset instant of an exhausted quota.
    internal static TimeSpan? LimitWait(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        if (retry?.Delta is { } delta) return delta;
        if (retry?.Date is { } date) return Max(date - DateTimeOffset.UtcNow);
        if (RateLimitRemaining(response) == 0 && response.Headers.TryGetValues("x-ratelimit-reset", out var values)
            && long.TryParse(values.FirstOrDefault(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var reset))
        {
            return Max(DateTimeOffset.FromUnixTimeSeconds(reset) - DateTimeOffset.UtcNow);
        }
        return null;
    }

    // The wait a refusal carries when it is a limit: the one it asks, else none named (zero, which the
    // caller holds for its floor) for a 429 or GitHub's secondary limit, which a 403 says only in its
    // body. A bare 403 is no limit.
    static TimeSpan? Limit(HttpResponseMessage response, string text)
    {
        if (response.StatusCode is not (HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)) return null;
        if (LimitWait(response) is { } wait) return wait;
        return response.StatusCode == HttpStatusCode.TooManyRequests || text.Contains("secondary rate limit", StringComparison.OrdinalIgnoreCase) ? TimeSpan.Zero : null;
    }

    static TimeSpan Max(TimeSpan span)
    {
        return span < TimeSpan.Zero ? TimeSpan.Zero : span;
    }

    async Task<JsonElement> Read(HttpResponseMessage response, CancellationToken ct)
    {
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new GitHubException(response.StatusCode, $"{(int)response.StatusCode} {response.RequestMessage?.Method} {response.RequestMessage?.RequestUri?.PathAndQuery}: {Truncate(text)}{Refused(response)}", RateLimitRemaining(response), Limit(response, text))
            {
                BaseMoved = response.StatusCode == HttpStatusCode.MethodNotAllowed && text.Contains("Base branch was modified", StringComparison.OrdinalIgnoreCase),
            };
        }
        if (string.IsNullOrWhiteSpace(text))
        {
            return default;
        }
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    // What a 401 adds to its message: the setting the token came from, never the token.
    string Refused(HttpResponseMessage response)
    {
        if (response.StatusCode != HttpStatusCode.Unauthorized) return "";
        var source = _token is { } current ? $" ({current.Source})" : "";
        return $" — the harness's GitHub token{source} was refused twice";
    }

    static long? RateLimitRemaining(HttpResponseMessage response)
    {
        return response.Headers.TryGetValues("x-ratelimit-remaining", out var values)
            && long.TryParse(values.FirstOrDefault(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var left) ? left : null;
    }

    static string? NextLink(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Link", out var values)) return null;
        var match = NextRel().Match(string.Join(",", values));
        return match.Success ? match.Groups[1].Value : null;
    }

    static string Truncate(string s)
    {
        return s.Length <= 300 ? s : s[..300];
    }

    [GeneratedRegex("<([^>]+)>;\\s*rel=\"next\"")]
    private static partial Regex NextRel();

    [GeneratedRegex("[?&]per_page=([0-9]+)")]
    private static partial Regex PerPageParameter();
}
