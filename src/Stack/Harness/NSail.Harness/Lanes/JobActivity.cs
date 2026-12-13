// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text;
using System.Text.Json;
using NSail.Harness.Jobs;
using NSail.Harness.Planning;

namespace NSail.Harness.Lanes;

// What a running job is doing now and when its log last moved, read off the log at each look. An
// agent's line is the last text it said itself, never a command or a tool's input or output (where
// env values and tokens show); a build's is its step. A log that cannot be read leaves both unset.
public static class JobActivity
{
    public const int LineCap = 200;

    // Only the log's end is read: a dev log runs to megabytes and the status page and a job's page
    // refresh often.
    const int WindowBytes = 1 << 20;

    // What a job's page and its /log read at most from the end of its log, however many lines are asked for.
    const int MaxReadBytes = 32 << 20;

    // The job's kind of work: an agent's (dev, analyze, review, QA — a QA script drives an agent and
    // its stream lands in the same log), a build's (a gate), or another.
    public enum Shape
    {
        Agent,
        Build,
        Other,
    }

    public static Shape ShapeOf(WorkItem item)
    {
        if (item.Kind is WorkKind.Gate or WorkKind.Main) return Shape.Build;
        if (item.Kind is WorkKind.Dev or WorkKind.Analyze or WorkKind.Review or WorkKind.Qa) return Shape.Agent;
        return Shape.Other;
    }

    // The limit is the one the job already runs under: an agent's longest foreground command (its
    // step's minutes where the agent sets none, or for a QA script, which drives the agent outside
    // that ceiling), a build's step timeout once it holds its turn, any other job's step timeout. A build
    // waiting for its turn is a queue, never stale.
    public static RunningJob Read(RunningJob job, JobStep? step, TimeSpan? longestCommand, bool waitingTurn)
    {
        var shape = ShapeOf(job.Item);
        var (lines, wrote) = Tail(job.LogPath);
        string? doing = shape switch
        {
            Shape.Agent => lines is null ? null : LastWords(lines),
            Shape.Build => waitingTurn ? RunningJob.WaitingForTurn : lines is null ? null : BuildStep(lines),
            _ => null,
        };
        return job with { Doing = doing, LastWrote = wrote, SilenceLimit = Limit(job.Item, shape, step, longestCommand, waitingTurn) };
    }

    static TimeSpan? Limit(WorkItem item, Shape shape, JobStep? step, TimeSpan? longestCommand, bool waitingTurn)
    {
        if (step is null) return null;
        return shape switch
        {
            Shape.Agent when !(item.Kind == WorkKind.Qa && step.Command is not null) && longestCommand is { } ceiling => ceiling,
            Shape.Build when waitingTurn => null,
            Shape.Build => item.Kind == WorkKind.Main ? MainGateJob.Timeout(step) : GateJob.Timeout(step),
            _ => TimeSpan.FromMinutes(step.Minutes),
        };
    }

    // The log's last lines, oldest first, and when it was last written; nothing when it cannot be read.
    internal static (IReadOnlyList<string>? Lines, DateTimeOffset? Wrote) Tail(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            // The open handle's time: a directory entry can lag behind a file still held for writing.
            var wrote = new DateTimeOffset(File.GetLastWriteTimeUtc(stream.SafeFileHandle), TimeSpan.Zero);
            return (Window(stream).Select(l => l.TrimEnd('\r')).ToList(), wrote);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return (null, null);
        }
    }

    // The log's last `lines` lines as text, read backwards from its end until they are found or
    // MaxReadBytes is read, whatever the file's size. A log cut by the cap says so on its first line.
    public static string LastLines(string path, int lines)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var end = stream.Length;
        var start = end;
        var newlines = 0;
        var chunks = new List<byte[]>();
        while (start > 0 && newlines <= lines && end - start < MaxReadBytes)
        {
            var size = (int)Math.Min(WindowBytes, start);
            start -= size;
            stream.Seek(start, SeekOrigin.Begin);
            var chunk = new byte[size];
            stream.ReadExactly(chunk);
            newlines += chunk.AsSpan().Count((byte)'\n');
            chunks.Add(chunk);
        }
        var all = new byte[end - start];
        var at = all.Length;
        foreach (var chunk in chunks)
        {
            at -= chunk.Length;
            Buffer.BlockCopy(chunk, 0, all, at, chunk.Length);
        }
        var parts = Encoding.UTF8.GetString(all).Split('\n').ToList();
        // A read that starts mid-line drops that line's broken head, unless it is all there is.
        if (start > 0 && parts.Count > 1) parts.RemoveAt(0);
        var text = string.Join('\n', parts.TakeLast(lines));
        return start > 0 && parts.Count < lines ? $"[the log is cut: only its last {MaxReadBytes >> 20} MB is read]\n{text}" : text;
    }

    static List<string> Window(FileStream stream)
    {
        var skip = Math.Max(0, stream.Length - WindowBytes);
        stream.Seek(skip, SeekOrigin.Begin);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var lines = reader.ReadToEnd().Split('\n').ToList();
        // A window that starts mid-line drops that line's broken head.
        if (skip > 0 && lines.Count > 0) lines.RemoveAt(0);
        return lines;
    }

    // The last text block of an assistant event in a stream-json log, its first line cut to LineCap.
    internal static string? LastWords(IReadOnlyList<string> lines)
    {
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            if (!lines[i].StartsWith('{') || !lines[i].Contains("\"assistant\"", StringComparison.Ordinal)) continue;
            if (TextOf(lines[i]) is { } text && Line(text) is { } line) return line;
        }
        return null;
    }

    static string? TextOf(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("type", out var type) || type.GetString() != "assistant") return null;
            if (!e.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) return null;
            if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return null;
            string? last = null;
            foreach (var c in content.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || !c.TryGetProperty("type", out var ct) || ct.GetString() != "text") continue;
                if (c.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String && text.GetString() is { } s && s.Trim().Length > 0) last = s;
            }
            return last;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // A text's first non-empty line, at most LineCap characters, with «…» where it was cut.
    internal static string? Line(string text)
    {
        var first = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        if (first is null) return null;
        if (first.Length <= LineCap && !text.Trim().Contains('\n')) return first;
        return first[..Math.Min(first.Length, LineCap - 1)].TrimEnd() + "…";
    }

    // A build's step, off the last step its log names: the house builder writes `> dotnet test …`
    // before its tests, `dotnet test` prints `Test run for …` as it starts each project.
    internal static string BuildStep(IReadOnlyList<string> lines)
    {
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            var line = lines[i];
            if (line.StartsWith("> dotnet test", StringComparison.Ordinal) || line.Contains("Test run for ", StringComparison.Ordinal)) return RunningJob.Testing;
            if (line.StartsWith("> dotnet ", StringComparison.Ordinal)) return RunningJob.Building;
        }
        return RunningJob.Building;
    }
}
