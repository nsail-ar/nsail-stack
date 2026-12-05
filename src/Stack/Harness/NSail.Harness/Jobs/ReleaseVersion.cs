// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;

namespace NSail.Harness.Jobs;

// The version a product's cut ships, never typed: the first is 0.1.0; after that a `feat` among the
// commits that reach the product since its newest tag is a minor, anything else a patch. A packages
// cut keeps its line instead: always the patch, whatever the commits, because the consumers that pin
// it read one `0.1.N` line (WorkerOptions.Packages). A number is
// claimed by a tag or by a version the board holds (one whose tag was deleted too), and a claimed
// number is walked past: a version names one build for good. A tag is `{prefix}v{version}`, the
// prefix `{product}/` for a product (WorkerOptions.TagPrefix), empty for a repository that releases
// one thing.
public static partial class ReleaseVersion
{
    public const string First = "0.1.0";

    public static string TagOf(string prefix, string version)
    {
        return $"{prefix}v{version}";
    }

    // The newest tag `{prefix}vX.Y.Z` by its numbers (v0.10.0 is newer than v0.9.0); null with none.
    public static string? Last(string prefix, IEnumerable<string> tags)
    {
        return tags.Select(t => (Tag: t, Numbers: NumbersOf(prefix, t))).Where(t => t.Numbers is not null)
            .OrderByDescending(t => t.Numbers!.Value).Select(t => t.Tag).FirstOrDefault();
    }

    // The version that follows the tag for these commit subjects, claims aside. A story's commit is
    // titled `{key}#{n}: {type}: ...`, so the story's name comes off before the type is read.
    public static string After(string prefix, string? last, IEnumerable<string> subjects, string key, bool patches = false)
    {
        if (last is null || NumbersOf(prefix, last) is not { } n) return First;
        if (patches) return Format(n.Major, n.Minor, n.Patch + 1);
        var story = new Regex($"^{Regex.Escape(key)}#[0-9]+: ", RegexOptions.CultureInvariant);
        var minor = subjects.Any(s => Feature().IsMatch(story.Replace(s, "")));
        return minor ? Format(n.Major, n.Minor + 1, 0) : Format(n.Major, n.Minor, n.Patch + 1);
    }

    // The version to cut: the one that follows the newest tag, or the first one after it nobody claims.
    public static Task<string> Next(string prefix, IReadOnlyCollection<string> tags, IEnumerable<string> subjects, string key, Func<string, Task<bool>> held, bool patches = false)
    {
        return Unclaimed(prefix, After(prefix, Last(prefix, tags), subjects, key, patches), tags, held);
    }

    // The version, its patch raised while a tag or the board (`held`, asked by the version's tag
    // name) claims the number.
    public static async Task<string> Unclaimed(string prefix, string version, IReadOnlyCollection<string> tags, Func<string, Task<bool>> held)
    {
        while (tags.Contains(TagOf(prefix, version)) || await held(TagOf(prefix, version)))
        {
            var n = NumbersOf(prefix, TagOf(prefix, version)) ?? throw new ArgumentException($"{version} is not a version (x.y.z)", nameof(version));
            version = Format(n.Major, n.Minor, n.Patch + 1);
        }
        return version;
    }

    static (int Major, int Minor, int Patch)? NumbersOf(string prefix, string tag)
    {
        var start = $"{prefix}v";
        if (!tag.StartsWith(start, StringComparison.Ordinal) || Numbers().Match(tag[start.Length..]) is not { Success: true } m) return null;
        return int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            && int.TryParse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var minor)
            && int.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var patch)
            ? (major, minor, patch) : null;
    }

    static string Format(int major, int minor, int patch)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{patch}");
    }

    [GeneratedRegex(@"^([0-9]+)\.([0-9]+)\.([0-9]+)$")] private static partial Regex Numbers();
    [GeneratedRegex(@"^feat(\(|!|:)")] private static partial Regex Feature();
}
