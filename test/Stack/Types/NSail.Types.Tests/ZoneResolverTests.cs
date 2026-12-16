// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;

namespace NSail.Types.Tests;

// data.md: a stored zone id resolves through NSail.Dates.Zones, so every reader agrees on an alias.
public sealed partial class ZoneResolverTests
{
    [GeneratedRegex(@"\bTryFindSystemTimeZoneById\b|\bFindSystemTimeZoneById\b")]
    private static partial Regex RawCall();

    [Fact]
    public void No_source_under_src_resolves_a_zone_raw_outside_Zones()
    {
        var offenders = new List<string>();
        var root = RepoRoot();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.*", SearchOption.AllDirectories))
        {
            var path = file.Replace('\\', '/');

            if (!(path.EndsWith(".cs") || path.EndsWith(".razor")) || path.Contains("/bin/") || path.Contains("/obj/")
                || path.EndsWith("/Dates/Zones.cs"))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);

            for (var index = 0; index < lines.Length; index++)
            {
                if (RawCall().IsMatch(lines[index]))
                {
                    offenders.Add($"{Path.GetRelativePath(root, file).Replace('\\', '/')}:{index + 1}");
                }
            }
        }

        Assert.True(offenders.Count == 0, "Raw zone lookups (use NSail.Dates.Zones):\n" + string.Join('\n', offenders));
    }

    static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NSail.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("NSail.sln not found above the test binaries.");
    }
}
