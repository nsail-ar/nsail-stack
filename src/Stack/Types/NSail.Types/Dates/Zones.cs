// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;

namespace NSail.Dates;

/// <summary>The one place a time-zone id becomes a <see cref="TimeZoneInfo"/>. A browser reports
/// tzdata aliases (<c>America/Buenos_Aires</c>) that a host without the alias files (Debian
/// splits them into <c>tzdata-legacy</c>) does not resolve raw; this resolves the id as given,
/// then as a Windows id, then through the <c>tzdata.zi</c> links. Nothing else calls
/// <c>FindSystemTimeZoneById</c>.</summary>
public static class Zones
{
    static readonly string[] DefaultDirs = ["/usr/share/zoneinfo", "/usr/share/lib/zoneinfo", "/usr/lib/zoneinfo"];
    static readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, string>> Links = new();
    static readonly IReadOnlyDictionary<string, string> NoLinks = new Dictionary<string, string>();

    public static bool TryFind(string? id, [NotNullWhen(true)] out TimeZoneInfo? zone)
    {
        zone = null;
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }
        id = id.Trim();
        if (TryDirect(id, out zone))
        {
            return true;
        }
        var links = LinksOf(Dir());
        var current = TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;
        if (current != id && TryDirect(current, out zone))
        {
            return true;
        }
        for (var hop = 0; hop < 4 && links.TryGetValue(current, out var target); hop++)
        {
            if (TryDirect(target, out zone))
            {
                return true;
            }
            current = target;
        }
        zone = null;
        return false;
    }

    /// <summary>The zone, or <see cref="TimeZoneNotFoundException"/> when the id resolves nowhere.</summary>
    public static TimeZoneInfo Find(string? id)
    {
        if (TryFind(id, out var zone))
        {
            return zone;
        }
        throw new TimeZoneNotFoundException($"The time zone ID '{id}' was not found.");
    }

    public static bool Exists(string? id)
    {
        return TryFind(id, out _);
    }

    /// <summary>The host's local zone id in the form a stored zone id takes: see <see cref="Canonical"/>.</summary>
    public static string LocalId => Canonical(TimeZoneInfo.Local.Id);

    /// <summary>The id as IANA: a Windows id that converts comes back converted, any other id as
    /// given. Stops at the conversion: tzdata <c>backward</c> aliases stay aliases, since .NET
    /// has no alias resolution.</summary>
    public static string Canonical(string id)
    {
        return TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) ? iana : id;
    }

    static bool TryDirect(string id, [NotNullWhen(true)] out TimeZoneInfo? zone)
    {
        try
        {
            return TimeZoneInfo.TryFindSystemTimeZoneById(id, out zone);
        }
        catch (Exception e) when (e is ArgumentException or InvalidTimeZoneException or IOException or UnauthorizedAccessException)
        {
            zone = null;
            return false;
        }
    }

    static string? Dir()
    {
        var tzdir = Environment.GetEnvironmentVariable("TZDIR");
        if (!string.IsNullOrEmpty(tzdir) && File.Exists(Path.Combine(tzdir, "tzdata.zi")))
        {
            return tzdir;
        }
        return DefaultDirs.FirstOrDefault(d => File.Exists(Path.Combine(d, "tzdata.zi")));
    }

    static IReadOnlyDictionary<string, string> LinksOf(string? dir)
    {
        if (dir is null)
        {
            return NoLinks;
        }
        return Links.GetOrAdd(dir, Read);
    }

    // tzdata.zi link lines: "L <target> <link>"
    static IReadOnlyDictionary<string, string> Read(string dir)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in File.ReadLines(Path.Combine(dir, "tzdata.zi")))
            {
                if (line.Length > 2 && line[0] == 'L' && line[1] == ' ')
                {
                    var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 3)
                    {
                        map[parts[2]] = parts[1];
                    }
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return map;
    }
}
