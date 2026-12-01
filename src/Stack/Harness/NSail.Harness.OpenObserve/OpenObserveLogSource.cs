// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using NSail.Harness.Watching;

namespace NSail.Harness.OpenObserve;

// The error lines of OpenObserve's logs stream, over its search API (SQL). The store's columns are
// the OpenTelemetry export's as OpenObserve flattens them: `service_name`, the logger in
// `instrumentation_library_name`, the message template in `body`, `exception_type` and
// `exception_stacktrace` (read behind `exception_inner_stacktrace`, the cause chain), the cell in
// `nsail_tenant`, `trace_id` when the line had one; a failed pass's `providercall`,
// `providerstatus` and `ratelimitremaining` (its placeholders, in any case).
//
// Each search takes its client from the factory, so a pooled connection gone bad is recycled with
// the factory's handler instead of held for the process's life.
public sealed class OpenObserveLogSource(IHttpClientFactory clients, OpenObserveOptions options) : ILogSource
{
    // The factory's client the search is sent on (AddOpenObserve names it).
    public const string Client = "OpenObserve";

    public string Name => "OpenObserve";

    public async Task<IReadOnlyList<LoggedError>> Errors(DateTimeOffset since, DateTimeOffset until, int max, CancellationToken ct = default)
    {
        var endpoint = options.Endpoint!.TrimEnd('/');
        var sql = $"SELECT * FROM \"{options.Stream}\" WHERE severity IN ('Error', 'Critical') ORDER BY _timestamp ASC";
        var body = new { query = new { sql, start_time = Microseconds(since), end_time = Microseconds(until), from = 0, size = max } };
        HttpRequestMessage Build()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}/api/{options.Organization}/_search") { Content = JsonContent.Create(body) };
            if (options.ResolveUsername() is { } user && options.ResolvePassword() is { } password)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{password}")));
            }
            return request;
        }
        var (response, text) = await Dispatch(Build, ct);
        using var answered = response;
        if (!response.IsSuccessStatusCode)
        {
            throw new ProviderException($"OpenObserve search answered {(int)response.StatusCode}: {text[..Math.Min(300, text.Length)]}", (int)response.StatusCode);
        }
        using var json = JsonDocument.Parse(text);
        return Rows(json.RootElement, endpoint, options);
    }

    // The search is a read: unanswered or cut off, it is sent once more, on a fresh request (one is
    // sent only once). An answer, any status, is returned as it came.
    async Task<(HttpResponseMessage Response, string Text)> Dispatch(Func<HttpRequestMessage> build, CancellationToken ct)
    {
        try
        {
            using var first = build();
            return await Send(first, ct);
        }
        catch (ProviderException e) when (e is ProviderTimeoutException or ProviderTransportException)
        {
            using var second = build();
            return await Send(second, ct);
        }
    }

    // The client's timeout cancels the call as the caller's stop does; only the caller's is a stop.
    async Task<(HttpResponseMessage Response, string Text)> Send(HttpRequestMessage request, CancellationToken ct)
    {
        var call = $"{request.Method} {request.RequestUri?.PathAndQuery}";
        HttpResponseMessage? response = null;
        try
        {
            response = await clients.CreateClient(Client).SendAsync(request, ct);
            return (response, await response.Content.ReadAsStringAsync(ct));
        }
        catch (TaskCanceledException e) when (!ct.IsCancellationRequested)
        {
            response?.Dispose();
            throw new ProviderTimeoutException($"timed out {call}: {e.Message}", e);
        }
        catch (HttpRequestException e) when (!ct.IsCancellationRequested)
        {
            response?.Dispose();
            throw new ProviderTransportException($"connection lost {call}: {e.Message}", e);
        }
    }

    internal static IReadOnlyList<LoggedError> Rows(JsonElement answer, string endpoint, OpenObserveOptions options)
    {
        if (!answer.TryGetProperty("hits", out var hits) || hits.ValueKind != JsonValueKind.Array) return [];
        var rows = new List<LoggedError>();
        foreach (var hit in hits.EnumerateArray())
        {
            if (!hit.TryGetProperty("_timestamp", out var stamp) || stamp.ValueKind != JsonValueKind.Number) continue;
            var at = DateTimeOffset.UnixEpoch.AddTicks(stamp.GetInt64() * 10);
            rows.Add(new LoggedError(
                at,
                Text(hit, "service_name") ?? "",
                Text(hit, "instrumentation_library_name") ?? "",
                Text(hit, "body") ?? "",
                Text(hit, "exception_type"),
                Stack(hit),
                Text(hit, "nsail_tenant") ?? "",
                Text(hit, "trace_id"),
                Link(endpoint, options, at),
                Field(hit, "providercall") is { ValueKind: JsonValueKind.String } call && call.GetString() is { Length: > 0 } named ? named : null,
                Number(hit, "providerstatus") is { } status and >= int.MinValue and <= int.MaxValue ? (int)status : null,
                Number(hit, "ratelimitremaining")));
        }
        return rows;
    }

    // The logs page around the line: a minute each side.
    static Uri Link(string endpoint, OpenObserveOptions options, DateTimeOffset at)
    {
        var from = Microseconds(at.AddMinutes(-1)).ToString(CultureInfo.InvariantCulture);
        var to = Microseconds(at.AddMinutes(1)).ToString(CultureInfo.InvariantCulture);
        return new Uri($"{endpoint}/web/logs?org_identifier={Uri.EscapeDataString(options.Organization)}&stream_type=logs&stream={Uri.EscapeDataString(options.Stream)}&from={from}&to={to}");
    }

    // The causes first, outermost to innermost, so a cut keeps the cause.
    static string? Stack(JsonElement hit)
    {
        var frames = Text(hit, "exception_stacktrace");
        if (Text(hit, "exception_inner_stacktrace") is not { } causes) return frames;
        return frames is null ? causes : $"{causes}\n   --- End of inner exception stack trace ---\n{frames}";
    }

    static string? Text(JsonElement hit, string name)
    {
        return hit.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    }

    // A record attribute's column, in whatever case the store kept the placeholder's name.
    static JsonElement? Field(JsonElement hit, string name)
    {
        foreach (var column in hit.EnumerateObject())
        {
            if (string.Equals(column.Name, name, StringComparison.OrdinalIgnoreCase)) return column.Value;
        }
        return null;
    }

    // An attribute OpenObserve stored as a number, or as the number's text.
    static long? Number(JsonElement hit, string name)
    {
        if (Field(hit, name) is not { } v) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        return v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
    }

    static long Microseconds(DateTimeOffset at)
    {
        return (at - DateTimeOffset.UnixEpoch).Ticks / 10;
    }
}
