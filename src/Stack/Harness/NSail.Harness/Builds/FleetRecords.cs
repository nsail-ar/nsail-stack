// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Harness.Lanes;

namespace NSail.Harness.Builds;

// The fleet's suite records: each suite's last whole run as the one commit of a ref of its own on the
// repository's remote (refs/harness/suites/{worker}), so a PR's gate on any machine selects by it. A ref
// per suite: two machines publishing different suites at once never race for one ref. Reached by
// address, never through a remote-tracking ref a seat can move.
public static class FleetRecords
{
    public const string Prefix = "refs/harness/suites/";

    const string File = "record.json";

    // Null once published, else why not.
    public static async Task<string?> Publish(string url, IReadOnlyList<string> guard, SuiteRecord record, string name, string email, CancellationToken ct = default)
    {
        var stage = Directory.CreateTempSubdirectory("harness-suite-").FullName;
        try
        {
            await System.IO.File.WriteAllTextAsync(Path.Combine(stage, File), SuiteRecords.Write(record), ct);
            await Shell.Git(ct, stage, "init", "-q");
            await Shell.Git(ct, stage, "add", File);
            await Shell.Git(ct, stage, "-c", $"user.name={name}", "-c", $"user.email={email}", "commit", "-q", "-m", $"{record.Worker} at {record.Sha}");
            await Shell.Git(ct, stage, [.. guard, "push", "-q", "--force", url, $"HEAD:{Prefix}{record.Worker}"]);
            return null;
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return e.Message;
        }
        finally
        {
            Directory.Delete(stage, recursive: true);
        }
    }

    // Every suite's record on the remote, fetched into the checkout at dir; Failure says why none could
    // be read. A record that does not parse is no record.
    public static async Task<(IReadOnlyList<SuiteRecord> Records, string? Failure)> Read(string dir, string url, IReadOnlyList<string> guard, CancellationToken ct = default)
    {
        try
        {
            var refs = (await Shell.GitOut(ct, dir, [.. guard, "ls-remote", url, $"{Prefix}*"]))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\t')).Where(l => l.Length == 2).Select(l => l[1].Trim()).ToList();
            if (refs.Count == 0) return ([], null);
            await Shell.Git(ct, dir, [.. guard, "fetch", "-q", "--no-tags", url, .. refs]);
            var head = Path.Combine(dir, await Shell.GitOut(ct, dir, "rev-parse", "--git-path", "FETCH_HEAD"));
            var records = new List<SuiteRecord>();
            foreach (var line in await System.IO.File.ReadAllLinesAsync(head, ct))
            {
                if (line.Split('\t')[0] is not { Length: > 0 } sha) continue;
                if (SuiteRecords.Parse(await Shell.GitOut(ct, dir, "show", $"{sha}:{File}")) is { } record) records.Add(record);
            }
            return (records, null);
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return ([], e.Message);
        }
    }
}
