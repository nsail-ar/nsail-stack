// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Http;
using NSail.Harness.Lanes;
using NSail.Harness.Reading;
using NSail.Injection.Annotations;
using NSail.Messaging;
using NSail.Problems;

namespace NSail.Harness.Api;

// The read door's answers, each written in the log of the job whose token asked (ControlGate set its
// door): the seat reads what a hand reads to unstick the line, and the harness holds every credential.
[Injectable]
public sealed class ReadHandler(IHttpContextAccessor http, IHandler<GetStatus, HarnessStatus> status, JobHistory history, IEnumerable<ITelemetry> telemetry, CloudflareReader cloudflare, Repositories.RepositorySet repos) :
    IHandler<ReadStatus, HarnessStatus>,
    IHandler<ReadJobLog, JobLogPage>,
    IHandler<ReadTelemetry, TelemetryLines>,
    IHandler<ReadCloudflare, CloudflareAnswer>,
    IHandler<ReadRuns, StoryRuns>
{
    // Lines of a job log a page holds.
    internal const int PageLines = 200;

    // Characters of a line a page holds: an agent's event stream writes a whole tool answer in one line.
    internal const int LineLength = 1000;

    ReadDoor Door => http.HttpContext?.Items[typeof(ReadDoor)] as ReadDoor
        ?? throw (BusinessException)BusinessProblem.InvalidState("no read door: the route is the read door's alone");

    public async Task<HarnessStatus> Handle(ReadStatus message, CancellationToken cancellationToken = default)
    {
        Door.Log("status");
        return await status.Handle(new GetStatus(), cancellationToken);
    }

    public async Task<JobLogPage> Handle(ReadJobLog message, CancellationToken cancellationToken = default)
    {
        var door = Door;
        door.Log($"job_log story={message.Story?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"} job={message.Job ?? "-"} page={message.Page}");
        var all = history.Jobs();
        var asked = string.IsNullOrWhiteSpace(message.Job) ? null : message.Job.Trim();
        if (asked is null && message.Story is null) throw (BusinessException)BusinessProblem.RuleViolation("harness.read.job_log", "job_log names a job or a story, and this call names neither");
        var job = asked is not null ? Named(all, asked) : all.LastOrDefault(j => j.Story == message.Story);
        if (job is null && asked is not null) throw (BusinessException)NoJob(all, asked);
        if (job is null) throw (BusinessException)BusinessProblem.NotFound("JobRecord", message.Story!.Value);
        var lines = File.Exists(job.LogPath) ? await ReadShared(job.LogPath, cancellationToken) : [];
        var pages = Math.Max(1, (lines.Length + PageLines - 1) / PageLines);
        var end = lines.Length - message.Page * PageLines;
        return new JobLogPage
        {
            Job = job.Id,
            Work = job.Work,
            Page = message.Page,
            Pages = pages,
            Lines = end <= 0 ? [] : [.. lines[Math.Max(0, end - PageLines)..end].Select(Cut)],
            Jobs = job.Story is { } story ? [.. all.Where(j => j.Story == story).Reverse()] : [job],
        };
    }

    // Jobs a miss names.
    internal const int NearestJobs = 5;

    // A job's log is stamped after its id, so its name carries another second: either one names the job.
    static JobRecord? Named(IReadOnlyList<JobRecord> all, string asked)
    {
        var name = asked.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ? asked[..^4] : asked;
        return all.FirstOrDefault(j => j.Id == asked)
            ?? all.LastOrDefault(j => string.Equals(j.Id, name, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFileNameWithoutExtension(j.LogPath), name, StringComparison.OrdinalIgnoreCase));
    }

    // The miss names this machine's newest jobs of the same holder, so the next call can name one.
    static Problem NoJob(IReadOnlyList<JobRecord> all, string asked)
    {
        var holder = HolderOf(asked);
        var near = all.Where(j => j.Id.EndsWith($"-{holder}", StringComparison.OrdinalIgnoreCase)).OrderByDescending(j => j.Started).Take(NearestJobs).Select(j => j.Id).ToList();
        var message = near.Count > 0
            ? $"No job {asked} on this machine. Its newest jobs of {holder}: {string.Join(", ", near)}"
            : $"No job {asked} on this machine, and none of {holder}";
        return new Problem(BusinessProblem.NotFoundCode, "Resource not found", [new Issue(BusinessProblem.NotFoundCode, message, "JobRecord", new Dictionary<string, string> { ["entity"] = "JobRecord", ["id"] = asked })], 404);
    }

    // What follows the time in a job's id (MMddHHmmss-) or in its log's name (yyyyMMdd-HHmmss-).
    static string HolderOf(string asked)
    {
        var name = asked.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ? asked[..^4] : asked;
        var parts = name.Split('-', 3);
        if (parts.Length == 3 && parts[0].Length == 8 && parts[1].Length == 6 && parts[0].All(char.IsAsciiDigit) && parts[1].All(char.IsAsciiDigit)) return parts[2];
        return name[(name.IndexOf('-', StringComparison.Ordinal) + 1)..];
    }

    // Never between the two halves of a surrogate pair, which would reach the reader as a broken character.
    static string Cut(string line)
    {
        if (line.Length <= LineLength) return line;
        var kept = char.IsHighSurrogate(line[LineLength - 1]) ? LineLength - 1 : LineLength;
        return $"{line[..kept]}… [{line.Length - kept} characters cut]";
    }

    // A running job's log is open for writing: read beside its writer.
    static async Task<string[]> ReadShared(string path, CancellationToken ct)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(file);
        return (await reader.ReadToEndAsync(ct)).Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n').Split('\n');
    }

    public async Task<TelemetryLines> Handle(ReadTelemetry message, CancellationToken cancellationToken = default)
    {
        var door = Door;
        door.Log($"telemetry stream={message.Stream} hours={message.Hours} filter={message.Filter ?? "-"}");
        var source = telemetry.FirstOrDefault() ?? throw (BusinessException)BusinessProblem.InvalidState("no telemetry source on this harness");
        var until = DateTimeOffset.UtcNow;
        try
        {
            var lines = await source.Lines(message.Stream, message.Filter, until.AddHours(-message.Hours), until, message.Max, cancellationToken);
            door.Log($"telemetry answered {lines.Count} line(s)");
            return new TelemetryLines { Stream = message.Stream, Lines = lines };
        }
        catch (TelemetryRefusedException refused)
        {
            door.Log($"telemetry refused: {refused.Message}");
            throw (BusinessException)BusinessProblem.RuleViolation("harness.read.telemetry", refused.Message);
        }
    }

    public async Task<CloudflareAnswer> Handle(ReadCloudflare message, CancellationToken cancellationToken = default)
    {
        var door = Door;
        door.Log($"cloudflare {message.Method} {message.Path}");
        if (CloudflareReader.Refused(message.Method, message.Path) is { } why)
        {
            door.Log($"cloudflare refused: {why}");
            throw (BusinessException)BusinessProblem.RuleViolation("harness.read.cloudflare", why);
        }
        try
        {
            var (code, body) = await cloudflare.Get(message.Path, cancellationToken);
            door.Log($"cloudflare answered {code}");
            return new CloudflareAnswer { Status = code, Body = body };
        }
        catch (InvalidOperationException none)
        {
            door.Log($"cloudflare refused: {none.Message}");
            throw (BusinessException)BusinessProblem.InvalidState(none.Message);
        }
    }

    public async Task<StoryRuns> Handle(ReadRuns message, CancellationToken cancellationToken = default)
    {
        Door.Log($"runs story={message.Story}");
        var prs = new List<PrRuns>();
        foreach (var state in new[] { "open", "merged" })
        {
            foreach (var found in await repos.PrsOf(message.Story, state, cancellationToken))
            {
                var repo = repos.Of(found.Repo);
                var pr = await repo.Pr(found.Number, cancellationToken);
                var ci = await repo.Ci(pr.HeadRef, pr.HeadSha, cancellationToken);
                var failure = ci == Repositories.CiState.Red ? await repo.Failure(pr.HeadSha, cancellationToken) : null;
                prs.Add(new PrRuns
                {
                    Repository = found.Repo,
                    Number = pr.Number,
                    Title = pr.Title,
                    Open = pr.Open,
                    Head = pr.HeadSha,
                    Ci = ci.ToString(),
                    Failed = [.. failure?.Failed ?? new HashSet<string>()],
                    Tail = failure?.Tail,
                });
            }
        }
        return new StoryRuns { Prs = prs };
    }
}
