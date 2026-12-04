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

    // Balances the call's parentheses, skipping literals and comments so a "(" inside one, or
    // an apostrophe in a comment, does not end the argument list early or late.
    static string Arguments(string source, int start)
    {
        var depth = 1;

        for (var i = start; i < source.Length; i++)
        {
            var c = source[i];

            if (c == '"' || c == '\'')
            {
                i = LiteralEnd(source, i);
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                var end = source.IndexOf('\n', i);
                i = end < 0 ? source.Length - 1 : end;
            }
            else if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? source.Length - 1 : end + 1;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && --depth == 0)
            {
                return source[start..i];
            }
        }

        return source[start..];
    }

    // The index of the literal's closing quote. A verbatim string (@"...") escapes a quote by
    // doubling it; every other literal escapes with a backslash.
    static int LiteralEnd(string source, int open)
    {
        var quote = source[open];
        var verbatim = quote == '"' && open > 0 && source[open - 1] == '@';

        for (var i = open + 1; i < source.Length; i++)
        {
            if (verbatim)
            {
                if (source[i] == '"')
                {
                    if (i + 1 < source.Length && source[i + 1] == '"')
                    {
                        i++;
                        continue;
                    }

                    return i;
                }
            }
            else if (source[i] == '\\')
            {
                i++;
            }
            else if (source[i] == quote)
            {
                return i;
            }
        }

        return source.Length - 1;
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
