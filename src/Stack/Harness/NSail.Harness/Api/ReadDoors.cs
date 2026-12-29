// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace NSail.Harness.Api;

// The read door a seat asks through: a running job opens one, its token is the one credential its MCP
// server holds, and the door shuts with the job. The harness answers the reads with its own credentials;
// the seat's environment carries none of them.
public sealed class ReadDoors
{
    readonly ConcurrentDictionary<string, ReadDoor> open = new(StringComparer.Ordinal);

    public ReadDoor Open(int story, string logPath)
    {
        var door = new ReadDoor(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)), story, logPath);
        open[door.Token] = door;
        return door;
    }

    public void Close(ReadDoor door)
    {
        open.TryRemove(door.Token, out _);
    }

    public ReadDoor? Find(string? token)
    {
        return token is not null && open.TryGetValue(token, out var door) ? door : null;
    }
}

// One job's door: its story, and its log, where every call it answers is written.
public sealed class ReadDoor(string token, int story, string logPath)
{
    readonly Lock writing = new();

    public string Token { get; } = token;
    public int Story { get; } = story;
    public string LogPath { get; } = logPath;

    // The seat's own run appends to the same log: the line goes in shared, whole, or not at all.
    public void Log(string line)
    {
        lock (writing)
        {
            try
            {
                using var file = new FileStream(LogPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var w = new StreamWriter(file);
                w.WriteLine($"[read {DateTimeOffset.UtcNow:HH:mm:ss}] {line}");
            }
            catch (IOException)
            {
            }
        }
    }
}
