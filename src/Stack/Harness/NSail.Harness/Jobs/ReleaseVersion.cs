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

    // Whether the tag names a pre-release, `vX.Y.Z-suffix` (an image's, with no `v`): a build published beside the
    // versions, which is no release of its product — not its last one, not a line's newest, and nothing is walked for it.
    public static bool PreRelease(string tag)
    {
        return Suffixed().IsMatch(tag);
    }

    // The version a pre-release's tag is a build of (`X.Y.Z`); null where it reads as none.
    public static string? BuildOf(string prefix, string tag)
    {
        var start = $"{prefix}v";
        return tag.StartsWith(start, StringComparison.Ordinal) && tag.IndexOf('-', start.Length) is var dash and > 0 ? Read(tag[start.Length..dash]) : null;
    }

    // How the tag of a preview's build ends, by the release issue that asked for it.
    public static string Preview(int release)
    {
        return string.Create(CultureInfo.InvariantCulture, $"-preview.{release}");
    }

    // The next build of a version, `X.Y.Z-rc.N`: N one past the highest of its tags.
    public static string NextBuild(string prefix, string version, IEnumerable<string> tags)
    {
        var start = $"{TagOf(prefix, version)}-rc.";
        var last = tags.Where(t => t.StartsWith(start, StringComparison.Ordinal))
            .Select(t => int.TryParse(t[start.Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0).DefaultIfEmpty(0).Max();
        return string.Create(CultureInfo.InvariantCulture, $"{version}-rc.{last + 1}");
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

    // The number of an automatic cut while a release issue asks for `asked`: the one that follows the
    // newest tag while it stays under the asked one, else the newest tag's next patch; null when that
    // patch is the asked version or past it, and no number is free under it.
    public static async Task<string?> NextUnder(string prefix, IReadOnlyCollection<string> tags, IEnumerable<string> subjects, string key, Func<string, Task<bool>> held, string asked, bool patches = false)
    {
        var next = await Next(prefix, tags, subjects, key, held, patches);
        if (Compare(next, asked) < 0) return next;
        var patch = await Unclaimed(prefix, After(prefix, Last(prefix, tags), [], key, patches: true), tags, held);
        return Compare(patch, asked) < 0 ? patch : null;
    }

    // The version a milestone's title names for the product whose tags start with `prefix`:
    // `{prefix}vX.Y.Z`, or `{prefix}vX.Y` for its `.0`; null when the title reads as no version of it.
    public static string? Titled(string prefix, string? title)
    {
        var start = $"{prefix}v";
        if (title is null || !title.StartsWith(start, StringComparison.Ordinal) || title.Length == start.Length || !char.IsAsciiDigit(title[start.Length])) return null;
        return Read(title[start.Length..]);
    }

    // The other title a milestone of the version may bear, `{prefix}vX.Y`; null for a version that is no
    // line's first.
    public static string? ShortTitle(string prefix, string version)
    {
        return OpensLine(version) ? $"{prefix}v{version[..version.LastIndexOf('.')]}" : null;
    }

    // The version a text names: `X.Y.Z`, or `X.Y` for its `.0`, with a `v` before it or none; null when
    // it reads as no version.
    public static string? Read(string? written)
    {
        var numbers = (written ?? "").Trim();
        if (numbers.StartsWith('v') || numbers.StartsWith('V')) numbers = numbers[1..];
        if (Short().IsMatch(numbers)) numbers += ".0";
        return NumbersOf("", $"v{numbers}") is { } n && Format(n.Major, n.Minor, n.Patch) == numbers ? numbers : null;
    }

    // Whether the version is a line's first (`X.Y.0`), and whether its line (`X.Y`) comes before the other's.
    public static bool OpensLine(string version)
    {
        return NumbersOf("", $"v{version}") is { Patch: 0 };
    }

    // The line of a version: its first two numbers (`X.Y`).
    public static string LineOf(string version)
    {
        var n = NumbersOf("", $"v{version}") ?? throw new ArgumentException($"{version} is not a version (x.y.z)", nameof(version));
        return string.Create(CultureInfo.InvariantCulture, $"{n.Major}.{n.Minor}");
    }

    public static bool LineBefore(string a, string b)
    {
        var (x, y) = (NumbersOf("", $"v{a}"), NumbersOf("", $"v{b}"));
        if (x is null || y is null) throw new ArgumentException($"{(x is null ? a : b)} is not a version (x.y.z)");
        return (x.Value.Major, x.Value.Minor).CompareTo((y.Value.Major, y.Value.Minor)) < 0;
    }

    // Which of two versions (x.y.z) is the newer, by their numbers.
    public static int Compare(string a, string b)
    {
        var (x, y) = (NumbersOf("", $"v{a}"), NumbersOf("", $"v{b}"));
        if (x is null || y is null) throw new ArgumentException($"{(x is null ? a : b)} is not a version (x.y.z)");
        return x.Value.CompareTo(y.Value);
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
    [GeneratedRegex(@"^[0-9]+\.[0-9]+$")] private static partial Regex Short();
    [GeneratedRegex(@"(^|/)v?[0-9]+\.[0-9]+\.[0-9]+-")] private static partial Regex Suffixed();
    [GeneratedRegex(@"^feat(\(|!|:)")] private static partial Regex Feature();
}
