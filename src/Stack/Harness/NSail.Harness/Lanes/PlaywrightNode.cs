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

    static readonly ConcurrentDictionary<string, Lazy<Task<string?>>> Versions = new();

    // Sets the variable to the PATH's node when it is new enough; the version is read once per node.
    public static async Task Lend(IDictionary<string, string> env, Func<string, Task<string?>>? version = null)
    {
        if (env.ContainsKey(Variable) || Find(env.TryGetValue("PATH", out var path) ? path : null) is not { } node) return;
        var read = version is null ? await Versions.GetOrAdd(node, n => new(() => VersionOf(n))).Value : await version(node);
        if (Major(read) >= Oldest) env[Variable] = node;
    }

    // The first node on a PATH.
    public static string? Find(string? path)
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

    static async Task<string?> VersionOf(string node)
    {
        try
        {
            var r = await Shell.Run(node, ["--version"], Path.GetTempPath(), timeout: TimeSpan.FromSeconds(30));
            return r.ExitCode == 0 ? r.Output : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            return null;
        }
    }
}
