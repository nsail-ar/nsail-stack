// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Api;
using NSail.Harness.Board;
using NSail.Harness.Jobs;

namespace NSail.Harness.Planning;

// The versions the release issues name, by product, and whether each was walked.
internal static class ReleaseStandings
{
    // `releases`: every issue wearing the release label, open or closed. `prefixes`: each product's tag prefix
    // (ReleaseIssues.PrefixesOf). One closed as not planned judges nothing, and a version two issues name is walked once
    // neither is open.
    public static IReadOnlyList<ProductReleases> Of(IEnumerable<FiledStory> releases, IReadOnlyDictionary<string, string> prefixes, DateTimeOffset now)
    {
        return [.. releases.Where(r => !r.Muted).Select(r => (Issue: r, Named: Named(r.Milestone, prefixes))).Where(r => r.Named is not null)
            .GroupBy(r => r.Named!.Value.Product)
            .Select(p => new ProductReleases(p.Key, now, [.. p.GroupBy(r => r.Named!.Value.Version).Select(v => Standing(v.Key, [.. v.Select(r => r.Issue)]))
                .OrderByDescending(v => Version.Parse(v.Version))]))
            .OrderBy(p => p.Product, StringComparer.Ordinal)];
    }

    static ReleaseStanding Standing(string version, IReadOnlyList<FiledStory> issues)
    {
        var said = issues.Where(i => i.Open).MinBy(i => i.Number) ?? issues.MaxBy(i => i.Number)!;
        return new ReleaseStanding(version, said.Number, !said.Open);
    }

    static (string Product, string Version)? Named(Milestone? milestone, IReadOnlyDictionary<string, string> prefixes)
    {
        foreach (var (product, prefix) in prefixes.OrderByDescending(p => p.Value.Length))
        {
            if (ReleaseVersion.Titled(prefix, milestone?.Title) is { } version) return (product.ToLowerInvariant(), version);
        }
        return null;
    }
}
