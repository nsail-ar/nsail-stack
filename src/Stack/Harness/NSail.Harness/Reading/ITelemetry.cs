// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;

namespace NSail.Harness.Reading;

// Telemetry as the read door reads it with the harness's own credentials: the lines of one stream in a
// window (since, until], newest first, at most `max`. A source reads the streams its configuration
// lists: the test, qa and canary cells' and the harness's own whole; a production one only for its error
// lines, as the watch fingerprints them, since its other lines may carry personal data. Any other stream
// is refused (TelemetryRefusedException).
public interface ITelemetry
{
    Task<IReadOnlyList<IReadOnlyDictionary<string, string?>>> Lines(string stream, string? filter, DateTimeOffset since, DateTimeOffset until, int max, CancellationToken ct = default);
}

public sealed class TelemetryRefusedException(string message) : Exception(message);

// What a filter may be: one condition over the stream's own columns, no statement, no other table.
public static partial class TelemetryFilter
{
    public static string? Refused(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return null;
        if (filter.Contains(';') || filter.Contains("--", StringComparison.Ordinal) || filter.Contains("/*", StringComparison.Ordinal)) return "a filter is one condition: no `;` and no comment";
        return Statement().Match(filter) is { Success: true } m ? $"a filter is one condition: `{m.Value}` reaches past it" : null;
    }

    [GeneratedRegex(@"\b(select|from|union|join|with|insert|update|delete|drop|alter|create)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Statement();
}
