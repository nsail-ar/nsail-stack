// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.RegularExpressions;

namespace NSail.Harness;

// A test a story's analysis named as one its change must run: a test project by its folder,
// repository-relative with forward slashes, and a class of it by name; no class is the whole project.
public sealed record StoryTest(string Project, string? Class = null);

// The tests a story must run, as its analysis listed them (`tests.txt`, a line each: the project's
// folder, then a class) and as the harness says them on the story's thread, hidden
// (`harness:tests:<project>[ <class>]|…`): a gate of the story's PR runs them first.
public static class StoryTests
{
    static readonly Regex Line = new(@"^<!-- harness:tests:([^\r\n]*?) -->[ \t]*\r?$", RegexOptions.Multiline);
    static readonly Regex Folder = new(@"^[A-Za-z0-9_.\-]+(?:/[A-Za-z0-9_.\-]+)*$");
    static readonly Regex Name = new(@"^[A-Za-z_][A-Za-z0-9_]*$");

    // The lines of a `tests.txt` that read, in order and once each, and those that do not.
    public static (IReadOnlyList<StoryTest> Tests, IReadOnlyList<string> Unread) Read(string text)
    {
        var tests = new List<StoryTest>();
        var unread = new List<string>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var project = words[0].Replace('\\', '/').Trim('/');
            if (words.Length > 2 || !Folder.IsMatch(project) || project.Split('/').Contains("..") || words.Length == 2 && !Name.IsMatch(words[1]))
            {
                unread.Add(line);
                continue;
            }
            var test = new StoryTest(project, words.Length == 2 ? words[1] : null);
            if (!tests.Contains(test)) tests.Add(test);
        }
        return (tests, unread);
    }

    public static string Marker(IEnumerable<StoryTest> tests)
    {
        return $"<!-- harness:tests:{string.Join('|', tests.Select(t => t.Class is null ? t.Project : $"{t.Project} {t.Class}"))} -->";
    }

    // The list the newest of the comments carries, the bodies given oldest first; a later analysis that
    // lists none says an empty one, which stands. Null: no comment carries one.
    public static IReadOnlyList<StoryTest>? Of(IEnumerable<string> bodies)
    {
        IReadOnlyList<StoryTest>? newest = null;
        foreach (var body in bodies)
        {
            foreach (Match m in Line.Matches(body)) newest = Read(m.Groups[1].Value.Replace('|', '\n')).Tests;
        }
        return newest;
    }
}
