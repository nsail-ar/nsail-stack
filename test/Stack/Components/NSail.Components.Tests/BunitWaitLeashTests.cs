// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;

namespace NSail.Components.Tests;

// testing.md: a bUnit wait never passes its own timeout. bUnit takes a site's over
// BunitWaitTimeout's default, so one short timeout cuts the CI ceiling back down.
public sealed class BunitWaitLeashTests
{
    static readonly Regex WaitCall = new(@"\.WaitFor(?:Assertion|State|Element|Elements|Component|Components)(?:Async)?\s*(?:<[^>()]*>)?\s*\(", RegexOptions.Compiled);

    [Fact]
    public void NoBunitWaitPassesItsOwnTimeout()
    {
        var root = RepositoryRoot();
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "test"), "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") || file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            {
                continue;
            }

            var source = File.ReadAllText(file);

            foreach (Match match in WaitCall.Matches(source))
            {
                var arguments = Arguments(source, match.Index + match.Length);

                if (arguments.Contains("TimeSpan", StringComparison.Ordinal) || arguments.Contains("timeout:", StringComparison.Ordinal))
                {
                    var line = source.AsSpan(0, match.Index).Count('\n') + 1;
                    offenders.Add($"{Path.GetRelativePath(root, file)}:{line}");
                }
            }
        }

        Assert.Empty(offenders);
    }

    static string Arguments(string source, int start)
    {
        var depth = 1;

        for (var i = start; i < source.Length; i++)
        {
            if (source[i] == '(')
            {
                depth++;
            }
            else if (source[i] == ')' && --depth == 0)
            {
                return source[start..i];
            }
        }

        return source[start..];
    }

    static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NSail.sln")))
        {
            dir = dir.Parent;
        }

        return dir!.FullName;
    }
}
