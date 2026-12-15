// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;

namespace NSail.Telemetry;

/// <summary>The page a browser error came from, as a route shape: the query and fragment are
/// cut and any segment that reads as a value (an id, a number, an address, a long token)
/// becomes <c>{id}</c>, because the browser reports the address bar and the bar holds what the
/// person was looking at.</summary>
public static partial class BrowserPage
{
    const int MaxSegmentLength = 24;

    public static string Shape(string? page)
    {
        if (string.IsNullOrWhiteSpace(page))
        {
            return "/";
        }

        var path = page;

        if (Uri.TryCreate(page, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            path = uri.AbsolutePath;
        }

        var cut = path.IndexOfAny(['?', '#']);

        if (cut >= 0)
        {
            path = path[..cut];
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => IsRouteWord(segment) ? segment : "{id}");

        return "/" + string.Join('/', segments);
    }

    /// <summary>Frames as the source wrote them: a URL in a frame loses its query and fragment.</summary>
    public static string Frames(string? stack)
    {
        return string.IsNullOrEmpty(stack) ? string.Empty : Query().Replace(stack, string.Empty);
    }

    // A word of the app's own routes: letters and dashes, no digits, short. Everything else is
    // a value somebody filled the route with.
    static bool IsRouteWord(string segment)
    {
        return segment.Length <= MaxSegmentLength && Word().IsMatch(segment);
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z\-_]*$")]
    private static partial Regex Word();

    [GeneratedRegex(@"[?#][^\s):]*")]
    private static partial Regex Query();
}
