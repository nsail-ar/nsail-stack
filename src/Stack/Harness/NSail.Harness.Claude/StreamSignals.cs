// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using NSail.Harness.Agents;

namespace NSail.Harness.Claude;

public sealed record StreamSignals(bool QuotaRefused, DateTimeOffset? QuotaUntil, string? Result, IReadOnlyList<UsageWindow> Usage, AgentApiFailure? ApiFailure = null)
{
    // Whether the stream carried its result line: a run that ends on its own, however it ends, writes one.
    public bool Ended { get; init; }

    // The session and the turns the result line names: what a later run resumes, and what this one took.
    public string? Session { get; init; }

    public int? Turns { get; init; }

    // Whether the result line says the run stopped at its last turn.
    public bool TurnsSpent { get; init; }

    // The usage wall reads only from the stream's own top-level objects — a rate-limit event
    // rejected, the API's usage_limit_reached, a result with status 429 — never from prose,
    // since a story thread can quote "hit your weekly limit" (two false pauses did). So does the
    // API's failure: a result that ended on the API (`terminal_reason` api_error) with no status
    // (nothing answered) or a 5xx, or a 5xx status on its own. Any other status is an answer.
    public static StreamSignals Read(string output)
    {
        var refused = false;
        long resets = 0;
        string? result = null;
        AgentApiFailure? failed = null;
        IReadOnlyList<UsageWindow> usage = [];
        var ended = false;
        string? session = null;
        int? turns = null;
        var spent = false;
        foreach (var line in output.Split('\n'))
        {
            var t = line.Trim();
            if (t.Length == 0 || t[0] != '{') continue;
            JsonElement o;
            try
            {
                using var doc = JsonDocument.Parse(t);
                o = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }
            if (o.ValueKind != JsonValueKind.Object) continue;
            var type = Str(o, "type");
            if (type == "rate_limit_event" && o.TryGetProperty("rate_limit_info", out var windows) && Windows(windows) is { Count: > 0 } read) usage = read;
            if (type == "rate_limit_event" && o.TryGetProperty("rate_limit_info", out var info) && Str(info, "status") == "rejected")
            {
                refused = true;
                resets = Math.Max(resets, Long(info, "resetsAt"));
            }
            if (Str(o, "api_error") == "usage_limit_reached")
            {
                refused = true;
                if (o.TryGetProperty("api_error_params", out var ps) && ps.TryGetProperty("rate_limit_info", out var ri))
                {
                    resets = Math.Max(resets, Long(ri, "resetsAt"));
                }
            }
            if (type == "result")
            {
                ended = true;
                int? status = o.TryGetProperty("api_error_status", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt32() : null;
                if (status == 429) refused = true;
                failed = status >= 500 || (status is null && Str(o, "terminal_reason") == "api_error") ? new AgentApiFailure(status) : null;
                spent = Str(o, "subtype") == "error_max_turns" || Str(o, "terminal_reason") == "max_turns";
                result = Str(o, "result") ?? result;
                session = Str(o, "session_id") ?? session;
                if (o.TryGetProperty("num_turns", out var took) && took.ValueKind == JsonValueKind.Number && took.TryGetInt32(out var count)) turns = count;
            }
        }
        DateTimeOffset? until = resets > 0 ? DateTimeOffset.FromUnixTimeSeconds(resets) : null;
        return new StreamSignals(refused, until, result, usage, refused ? null : failed) { Ended = ended, Session = session, Turns = turns, TurnsSpent = spent };
    }

    // The lines Read can act on, small enough to keep from any depth of a run.
    public static bool IsSignal(string line)
    {
        var t = line.TrimStart();
        return t.Length > 0 && t[0] == '{'
            && (t.Contains("rate_limit_event", StringComparison.Ordinal) || t.Contains("usage_limit_reached", StringComparison.Ordinal)
                || t.Contains("\"result\"", StringComparison.Ordinal));
    }

    // A rate-limit event's quota windows (`unifiedWindows`: five_hour, seven_day, ...), each with
    // its share used and its reset; a window whose length the name does not tell is left out.
    internal static IReadOnlyList<UsageWindow> Windows(JsonElement info)
    {
        if (!info.TryGetProperty("unifiedWindows", out var all) || all.ValueKind != JsonValueKind.Object) return [];
        var windows = new List<UsageWindow>();
        foreach (var w in all.EnumerateObject())
        {
            TimeSpan? length = w.Name.StartsWith("five_hour", StringComparison.Ordinal) ? TimeSpan.FromHours(5)
                : w.Name.StartsWith("seven_day", StringComparison.Ordinal) ? TimeSpan.FromDays(7)
                : null;
            if (length is null || !w.Value.TryGetProperty("utilization", out var u) || u.ValueKind != JsonValueKind.Number) continue;
            windows.Add(new UsageWindow(w.Name, u.GetDouble(), DateTimeOffset.FromUnixTimeSeconds(Long(w.Value, "resetsAt")), length.Value));
        }
        return windows;
    }

    static string? Str(JsonElement o, string name)
    {
        return o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    static long Long(JsonElement o, string name)
    {
        return o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
    }
}
