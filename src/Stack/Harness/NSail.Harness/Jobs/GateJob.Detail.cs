// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text;
using System.Text.RegularExpressions;

namespace NSail.Harness.Jobs;

// What each failed test said, for the builder on another machine than the run's log: its error message
// and the stack lines inside the checkout, under the names block of every red comment.
public partial class GateJob
{
    internal const int DetailTests = 10;
    internal const int DetailMessageLines = 20;
    internal const int DetailFrames = 5;
    internal const int DetailChars = 12_000;

    // Frames a test's block keeps through the cut before the checkout is known: the repository's come after the framework's.
    const int KeptFrames = 40;

    // What the fences and the left-out line may take of DetailChars: a fence outruns the longest backtick run, at most a line long.
    const int FenceRoom = 1_000;

    // A line of a block longer than this is cut, so one line cannot take the whole block.
    internal const int DetailLineChars = 400;

    enum Part { Outside, Name, Head, Message, Stack, Frame, After }

    // Reads a runner's output line by line, saying which part of a failed test's block each line is.
    sealed class BlockReader
    {
        Part state = Part.Outside;

        public string? Name { get; private set; }

        public Part Read(string line)
        {
            var trimmed = line.Trim();
            if (FailedTest().IsMatch(line))
            {
                Name = TestTime().Replace(trimmed, "")["Failed ".Length..];
                state = Part.Name;
                return Part.Name;
            }
            if (state == Part.Outside) return Part.Outside;
            if (BlockEnd().IsMatch(line))
            {
                state = Part.Outside;
                return Part.Outside;
            }
            if (OtherSection().IsMatch(line))
            {
                state = Part.After;
                return Part.After;
            }
            if (trimmed == "Error Message:")
            {
                state = Part.Message;
                return Part.Head;
            }
            if (trimmed == "Stack Trace:")
            {
                state = Part.Stack;
                return Part.Head;
            }
            return state switch
            {
                Part.Message => Part.Message,
                Part.Stack => trimmed.StartsWith("at ", StringComparison.Ordinal) ? Part.Frame : Part.After,
                _ => Part.After,
            };
        }
    }

    // A cut's keeper that also saves, from the evicted head, the message and first frames of the first
    // tests that failed, so their entries survive the tail as their names do. One per run: it reads in order.
    internal static Func<string, bool> Keeper(Func<string, bool> keep)
    {
        var reader = new BlockReader();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var detailed = false;
        var message = 0;
        var frames = 0;
        return line =>
        {
            var part = reader.Read(line);
            if (part == Part.Name)
            {
                detailed = names.Add(reader.Name!) && names.Count <= DetailTests;
                message = 0;
                frames = 0;
            }
            if (keep(line)) return true;
            if (!detailed) return false;
            return part switch
            {
                Part.Head => true,
                Part.Message => ++message <= DetailMessageLines,
                Part.Frame => ++frames <= KeptFrames,
                _ => false,
            };
        };
    }

    // The entries of a red, under its names block: one per failed test, in the order they failed, capped;
    // empty when no test failed. No line in it reads as a runner's `Failed <name>` or a harness marker.
    internal static string Detail(string output, string dir)
    {
        var root = dir.TrimEnd('/', '\\');
        var reader = new BlockReader();
        var entries = new List<(string Name, List<string> Message, List<string> Frames)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        (string Name, List<string> Message, List<string> Frames)? current = null;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var part = reader.Read(line);
            if (part == Part.Name)
            {
                current = seen.Add(reader.Name!) ? (reader.Name!, [], []) : null;
                if (current is { } added) entries.Add(added);
                continue;
            }
            if (current is not { } entry) continue;
            if (part == Part.Message && entry.Message.Count < DetailMessageLines)
            {
                entry.Message.Add(line);
            }
            else if (part == Part.Frame && entry.Frames.Count < DetailFrames && RepositoryFrame(line, root) is { } frame)
            {
                entry.Frames.Add(frame);
            }
        }
        if (entries.Count == 0) return "";

        var blocks = new List<string>();
        var length = 0;
        foreach (var (name, message, frames) in entries.Take(DetailTests))
        {
            var block = new StringBuilder(Safe(name, root));
            foreach (var l in Margin(message)) block.Append('\n').Append("  ").Append(Safe(l, root));
            foreach (var f in frames) block.Append('\n').Append("  ").Append(Safe(f, root));
            var text = block.ToString();
            if (length + text.Length + 2 > DetailChars - FenceRoom) break;
            blocks.Add(text);
            length += text.Length + 2;
        }
        var body = string.Join("\n\n", blocks);
        var fence = new string('`', Math.Max(3, LongestTicks(body) + 1));
        var left = entries.Count - blocks.Count;
        return $"{fence}\n{body}\n{fence}" + (left > 0 ? $"\n{left} more failed test{(left == 1 ? "" : "s")} named above, with no entry here." : "");
    }

    // The blocks of a runner's output whose failed test is one of these (named as SuiteRecords.Reds names
    // them), and nothing else: what Failures and Detail read of those tests alone.
    internal static string Only(string output, IReadOnlySet<string> tests)
    {
        return Only(output, name => tests.Contains(name.IndexOf('(') is var at and > 0 ? name[..at].Trim() : name.Trim()));
    }

    static string Only(string output, Func<string, bool> wanted)
    {
        var reader = new BlockReader();
        var kept = new List<string>();
        var keep = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var part = reader.Read(line);
            if (part == Part.Name)
            {
                keep = wanted(reader.Name!);
            }
            if (part == Part.Outside) keep = false;
            if (keep) kept.Add(line);
        }
        return string.Join('\n', kept);
    }

    // The entries as a red comment carries them, after its names block; empty when no test failed.
    internal static string DetailOf(HarnessTexts texts, string output, string dir)
    {
        var entries = Detail(output, dir);
        return entries.Length == 0 ? "" : $"\n\n{HarnessTexts.Fill(texts.RedDetail, ("entries", entries))}";
    }

    // A frame that points inside the checkout, the checkout's own path taken out; null for any other.
    static string? RepositoryFrame(string line, string root)
    {
        var trimmed = line.Trim();
        var at = trimmed.LastIndexOf(" in ", StringComparison.Ordinal);
        if (at < 0) return null;
        if (root.Length == 0) return trimmed;
        var file = trimmed[(at + 4)..];
        if (!file.StartsWith(root, StringComparison.Ordinal)) return null;
        var relative = file[root.Length..].TrimStart('/', '\\');
        return $"{trimmed[..at]} in {relative}";
    }

    // The message's lines with the indentation they all share taken out.
    static IEnumerable<string> Margin(List<string> lines)
    {
        var margin = lines.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart().Length).DefaultIfEmpty(0).Min();
        return lines.Select(l => l.Length >= margin ? l[margin..] : l.TrimStart());
    }

    // A line as an entry carries it: the checkout's path out, cut to its length, and never read back as a
    // name (`Failed <name>`, which the runner's names and ReleaseJob.FailedIn read) nor open an HTML comment a marker is read from.
    static string Safe(string line, string root)
    {
        var text = root.Length == 0 ? line : line.Replace(root, "", StringComparison.Ordinal);
        text = text.Replace("<!--", "<! --", StringComparison.Ordinal);
        if (text.Length > DetailLineChars) text = text[..DetailLineChars] + "…";
        return text.TrimStart(" \t>".ToCharArray()).StartsWith("Failed ", StringComparison.Ordinal) ? $"· {text}" : text;
    }

    static int LongestTicks(string text)
    {
        var longest = 0;
        for (int run = 0, i = 0; i < text.Length; i++)
        {
            run = text[i] == '`' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }
        return longest;
    }

    // Where a test's block ends: the next result line, or the run's summary.
    [GeneratedRegex(@"^\s*(?:(?:Passed|Skipped)\s+\S|(?:Passed|Failed)!\s|Results File:|Total tests:)|^Test Run (?:Failed|Successful|Aborted)")] private static partial Regex BlockEnd();
    [GeneratedRegex(@"^\s*Standard (?:Output|Error) Messages:\s*$|^\s*Additional Information:\s*$")] private static partial Regex OtherSection();
}
