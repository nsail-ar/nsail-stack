// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using System.Text;
using OpenTelemetry;

namespace NSail.Telemetry;

/// <summary>Keeps, on every span the vendor instrumentations produce, only the tags of a closed
/// list; anything else is dropped before export, so a tag a package version adds tomorrow
/// (<c>enduser.id</c>, <c>user_agent.original</c>, a captured header) fails closed. <c>url.full</c>
/// is cut to its origin, and <c>url.path</c> is replaced by the route template
/// (<c>http.route</c>) or dropped where there is none, because a literal path and query carry
/// the ids, documents and search text the route was filled with. A database statement
/// (<c>db.query.text</c>, <c>db.statement</c>) keeps its template with every quoted string
/// literal masked to <c>?</c>; its parameters (<c>db.query.parameter.*</c>) are dropped. NSail's
/// own spans (<c>nsail.*</c>) have nothing to scrub. It is a processor rather
/// than a set of vendor options on purpose: an option renamed by the next package version
/// fails open and silently, a tag that is removed after the fact does not.</summary>
public sealed class Scrubber : BaseProcessor<Activity>
{
    const string UrlTag = "url.full";

    const string PathTag = "url.path";

    const string RouteTag = "http.route";

    const string OwnPrefix = "nsail.";

    static readonly string[] _statements = ["db.query.text", "db.statement"];

    static readonly HashSet<string> _allowed = new(StringComparer.Ordinal)
    {
        UrlTag,
        RouteTag,
        "http.request.method",
        "http.response.status_code",
        "url.scheme",
        "server.address",
        "server.port",
        "network.protocol.name",
        "network.protocol.version",
        "error.type",
        "db.system",
        "db.system.name",
        "db.namespace",
        "db.operation.name",
        "db.collection.name",
        "db.query.text",
        "db.statement",
        "otel.status_code",
        "aspnetcore.components.type",
        "aspnetcore.components.method",
        "aspnetcore.components.circuit.id",
    };

    public override void OnEnd(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);

        var route = data.GetTagItem(RouteTag) as string;
        var dropped = new List<string>();

        foreach (var tag in data.TagObjects)
        {
            if (!_allowed.Contains(tag.Key) && !tag.Key.StartsWith(OwnPrefix, StringComparison.Ordinal))
            {
                dropped.Add(tag.Key);
            }
        }

        foreach (var tag in dropped)
        {
            // SetTag(key, null) is how an Activity drops a tag; there is no Remove.
            data.SetTag(tag, null);
        }

        if (!string.IsNullOrEmpty(route))
        {
            data.SetTag(PathTag, route);
        }

        if (data.GetTagItem(UrlTag) is string url)
        {
            data.SetTag(UrlTag, Origin(url));
        }

        foreach (var tag in _statements)
        {
            if (data.GetTagItem(tag) is string sql)
            {
                data.SetTag(tag, Masked(sql));
            }
        }
    }

    static string? Origin(string url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.GetLeftPart(UriPartial.Authority) : null;
    }

    // A literal is masked whole or the rest of the statement goes with it: an unterminated one
    // masks to the end. Quoted identifiers and comments are copied, so a quote inside them does
    // not open a literal. E'' strings escape with a backslash, $tag$ strings close on their tag.
    static string Masked(string sql)
    {
        var masked = new StringBuilder(sql.Length);
        var i = 0;

        while (i < sql.Length)
        {
            var c = sql[i];
            var end = i + 1;

            if (c == '\'' || (c == '$' && DollarTag(sql, i) is not null))
            {
                end = LiteralEnd(sql, i);
                masked.Append('?');
                i = end;
                continue;
            }

            if (c == '"')
            {
                end = sql.IndexOf('"', i + 1) is var close and >= 0 ? close + 1 : sql.Length;
            }
            else if (c == '-' && At(sql, i + 1, '-'))
            {
                end = sql.IndexOf('\n', i) is var line and >= 0 ? line : sql.Length;
            }
            else if (c == '/' && At(sql, i + 1, '*'))
            {
                end = sql.IndexOf("*/", i + 2, StringComparison.Ordinal) is var close and >= 0 ? close + 2 : sql.Length;
            }
            else if (char.IsLetterOrDigit(c) || c == '_' || c == '@')
            {
                // A word is copied whole, so the $ in $1 or a$b never opens a dollar-quoted string.
                while (end < sql.Length && (char.IsLetterOrDigit(sql[end]) || sql[end] is '_' or '$'))
                {
                    end++;
                }

                if (end - i == 1 && c is 'E' or 'e' && At(sql, end, '\''))
                {
                    masked.Append('?');
                    i = LiteralEnd(sql, end, escapes: true);
                    continue;
                }
            }

            masked.Append(sql, i, end - i);
            i = end;
        }

        return masked.ToString();
    }

    static int LiteralEnd(string sql, int start, bool escapes = false)
    {
        if (sql[start] == '$')
        {
            var tag = DollarTag(sql, start)!;
            var close = sql.IndexOf(tag, start + tag.Length, StringComparison.Ordinal);

            return close >= 0 ? close + tag.Length : sql.Length;
        }

        var i = start + 1;

        while (i < sql.Length)
        {
            if (escapes && sql[i] == '\\')
            {
                i += 2;
            }
            else if (sql[i] == '\'' && At(sql, i + 1, '\''))
            {
                i += 2;
            }
            else if (sql[i] == '\'')
            {
                return i + 1;
            }
            else
            {
                i++;
            }
        }

        return sql.Length;
    }

    // $$ or $tag$, where a tag is an identifier that does not start with a digit ($1 is a parameter).
    static string? DollarTag(string sql, int start)
    {
        var i = start + 1;

        if (i < sql.Length && char.IsDigit(sql[i]))
        {
            return null;
        }

        while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_'))
        {
            i++;
        }

        return At(sql, i, '$') ? sql[start..(i + 1)] : null;
    }

    static bool At(string sql, int index, char c)
    {
        return index < sql.Length && sql[index] == c;
    }
}
