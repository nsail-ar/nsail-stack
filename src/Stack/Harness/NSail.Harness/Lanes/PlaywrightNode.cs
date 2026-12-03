// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Globalization;

namespace NSail.Harness.Lanes;

// The node a lane's Playwright drives its browser through: the machine's own, the one on the lane's PATH,
// rather than the one the library bundles beside it (`bin/.playwright/node`). That one is linked against
// libatomic.so.1, which a minimal Linux image lacks and only root installs, so it fails on every slot
// of such a box while Chromium itself starts; the machine's node already runs every npm step there.
// One the lane's Variables name stays, and one older than Playwright accepts is not lent.
public static class PlaywrightNode
{
    public const string Variable = "PLAYWRIGHT_NODEJS_PATH";

    // The oldest major version Playwright's driver runs on.
    public const int Oldest = 18;

    // Major versions read, by node. Only a read that answered one is kept: one that failed or timed out is read again
    // by the next lane, so a busy start does not leave the process on the bundled node.
    static readonly ConcurrentDictionary<string, Lazy<Task<int?>>> Versions = new();

    // Why a lane was lent nothing, each reason logged once.
    static readonly ConcurrentDictionary<string, byte> Declined = new();

    // Sets the variable to the PATH's node when it is new enough. A node not lent is logged once with why,
    // so a box left on the bundled node reads apart from one whose machine node fails.
    public static async Task Lend(IDictionary<string, string> env, ILogger? log = null, CancellationToken ct = default, Func<string, CancellationToken, Task<string?>>? version = null)
    {
        if (env.ContainsKey(Variable)) return;
        if (Find(env.TryGetValue("PATH", out var path) ? path : null) is not { } node)
        {
            Decline(log, "no node on the lane's PATH");
            return;
        }
        var major = await Read(node, version ?? VersionOf, ct);
        if (major is null) Decline(log, $"{node} did not report its version");
        else if (major < Oldest) Decline(log, $"{node} is version {major}, older than {Oldest}");
        else env[Variable] = node;
    }

    static async Task<int?> Read(string node, Func<string, CancellationToken, Task<string?>> version, CancellationToken ct)
    {
        // The read is shared by every lane waiting on it, so it runs on no one lane's token; each waits on its own.
        var lazy = Versions.GetOrAdd(node, n => new(() => Safe(version, n)));
        var major = await lazy.Value.WaitAsync(ct);
        if (major is null) Versions.TryRemove(new KeyValuePair<string, Lazy<Task<int?>>>(node, lazy));
        return major;
    }

    static async Task<int?> Safe(Func<string, CancellationToken, Task<string?>> version, string node)
    {
        try
        {
            return Major(await version(node, CancellationToken.None));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            return null;
        }
    }

    static void Decline(ILogger? log, string why)
    {
        if (log is not null && Declined.TryAdd(why, 0))
        {
            log.LogWarning("Playwright drives through its bundled node, not the machine's: {Why}", why);
        }
    }

    // The first node on a PATH.
    internal static string? Find(string? path)
    {
        var name = OperatingSystem.IsWindows() ? "node.exe" : "node";
        return (path ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir.Trim('"'), name)).FirstOrDefault(File.Exists);
    }

    // `v22.23.5` is 22; anything else is none.
    internal static int? Major(string? version)
    {
        var v = version?.Trim().TrimStart('v');
        var dot = v?.IndexOf('.') ?? -1;
        return dot > 0 && int.TryParse(v![..dot], NumberStyles.None, CultureInfo.InvariantCulture, out var major) ? major : null;
    }

    static async Task<string?> VersionOf(string node, CancellationToken ct)
    {
        var r = await Shell.Run(node, ["--version"], Path.GetTempPath(), timeout: TimeSpan.FromSeconds(30), ct: ct, stdoutOnly: true);
        return r.ExitCode == 0 ? r.Output : null;
    }
}
