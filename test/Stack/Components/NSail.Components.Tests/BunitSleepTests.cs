// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;

namespace NSail.Components.Tests;

// testing.md: a bUnit test never sleeps for a result. Time a component reads goes through the
// TimeProvider it injects (HandWoundClock); a state is awaited with WaitForAssertion or a gate.
// A site that has no clock to wind and nothing to await says why here.
public sealed class BunitSleepTests
{
    static readonly Regex Sleep = new(@"\b(?:Task\.Delay|Thread\.Sleep)\s*\(", RegexOptions.Compiled);

    // File name -> sleeps it may hold, with the reason no clock or condition serves.
    static readonly Dictionary<string, (int Count, string Reason)> Exempt = new()
    {
        ["Fixtures/SelectStore.cs"] = (2, "the store's own simulated read latency, cancelled by the caller's token"),
        ["NsAutocompleteResolveTests.cs"] = (2, "a handler's simulated read latency, cancelled by the caller's token"),
        ["NsRemoteImageTests.cs"] = (2, "an absence has nothing to await after the handler unwound (one hop), and a poll under the leash where the disposed provider cannot serve WaitFor*"),
        ["NsAutocompleteNoValueTests.cs"] = (1, "an absence: the list an outlived search would open lands on the vendor's own continuation, which nothing exposes to await"),
        ["NsAutocompleteClearTests.cs"] = (1, "an absence: the list an outlived search would open lands on the vendor's own continuation, which nothing exposes to await"),
        ["NsDateRangeTests.cs"] = (1, "an absence past the vendor picker's own debounce, which no TimeProvider drives"),
        ["PickerEchoTests.cs"] = (2, "an absence past the vendor picker's own debounce, which no TimeProvider drives"),
    };

    [Fact]
    public void NoBunitSourceSleeps()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();
        var counts = new Dictionary<string, int>();

        foreach (var project in Directory.EnumerateFiles(Path.Combine(root, "test"), "*.csproj", SearchOption.AllDirectories))
        {
            if (!File.ReadAllText(project).Contains("Include=\"bunit\"", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var directory = Path.GetDirectoryName(project)!;

            foreach (var file in Directory.EnumerateFiles(directory, "*.*", SearchOption.AllDirectories).Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal)))
            {
                var relative = Path.GetRelativePath(directory, file).Replace('\\', '/');

                if (relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal))
                {
                    continue;
                }

                var lines = File.ReadAllLines(file);

                for (var i = 0; i < lines.Length; i++)
                {
                    var line = lines[i].TrimStart();

                    if (line.StartsWith("//", StringComparison.Ordinal) || !Sleep.IsMatch(line))
                    {
                        continue;
                    }

                    if (Exempt.ContainsKey(relative))
                    {
                        counts[relative] = counts.GetValueOrDefault(relative) + 1;
                    }
                    else
                    {
                        offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}");
                    }
                }
            }
        }

        foreach (var (file, (count, _)) in Exempt)
        {
            if (counts.GetValueOrDefault(file) != count)
            {
                offenders.Add($"{file}: exempt for {count} sleeps, holds {counts.GetValueOrDefault(file)}");
            }
        }

        Assert.Empty(offenders);
    }

    static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);

        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NSail.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException($"NSail.sln was not found above {AppContext.BaseDirectory}.");
    }
}
