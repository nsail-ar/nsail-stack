// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;

namespace NSail.Types.Tests;

// structure.md's comments policy: a comment states the rule the code carries, never the issue
// that asked for it, the person who ruled it or the day. Git holds those.
public sealed class CommentCitationTests
{
    static readonly string[] Extensions = [".cs", ".razor", ".ts", ".tsx", ".js", ".css"];

    static readonly string[] Skipped = ["/Migrations/", "/bin/", "/obj/", "/node_modules/", "/dist/"];

    static readonly Regex Opener = new(@"(?:^|[\s;{})])(//|/\*|@\*)", RegexOptions.Compiled);

    static readonly Regex Citation = new(
        @"[A-Za-z][\w-]*#\d+|\b(?:PR|issue|story)\s+#\d+|\(#\d+\)|\b(?:Leonardo|Emmanuel|Porro|Arias|Gru|Vigía)\b|\b20\d\d-\d\d-\d\d\b",
        RegexOptions.Compiled);

    [Fact]
    public void No_comment_under_src_cites_an_issue_a_person_or_a_date()
    {
        var offenders = new List<string>();
        var root = RepoRoot();

        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*", SearchOption.AllDirectories))
        {
            var path = file.Replace('\\', '/');

            if (!Extensions.Contains(Path.GetExtension(path)) || Skipped.Any(path.Contains))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            string? closer = null;

            for (var index = 0; index < lines.Length; index++)
            {
                var text = CommentText(lines[index], ref closer, Path.GetExtension(path) != ".css");

                if (text.Contains("Copyright (c)") || !Citation.IsMatch(text))
                {
                    continue;
                }

                offenders.Add($"{Path.GetRelativePath(root, file).Replace('\\', '/')}:{index + 1}");
            }
        }

        Assert.True(offenders.Count == 0, "Comments that cite an issue, a person or a date:\n" + string.Join('\n', offenders));
    }

    // The comment text of one line, following a block comment across lines.
    static string CommentText(string line, ref string? closer, bool lineComments)
    {
        var text = new System.Text.StringBuilder();
        var position = 0;

        while (position < line.Length)
        {
            if (closer is not null)
            {
                var end = line.IndexOf(closer, position, StringComparison.Ordinal);

                if (end < 0)
                {
                    text.Append(line, position, line.Length - position);
                    return text.ToString();
                }

                text.Append(line, position, end - position);
                position = end + closer.Length;
                closer = null;
                continue;
            }

            var opener = Opener.Match(line, position);

            if (!opener.Success)
            {
                break;
            }

            var token = opener.Groups[1];

            if (token.Value == "//")
            {
                if (lineComments)
                {
                    text.Append(line, token.Index, line.Length - token.Index);
                    return text.ToString();
                }

                position = token.Index + 2;
                continue;
            }

            closer = token.Value == "/*" ? "*/" : "*@";
            position = token.Index + 2;
        }

        return text.ToString();
    }

    static string RepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "NSail.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException($"NSail.sln was not found above {AppContext.BaseDirectory}.");
    }
}
