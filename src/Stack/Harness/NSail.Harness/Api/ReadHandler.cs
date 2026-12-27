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
        var job = message.Job is { } id ? all.FirstOrDefault(j => j.Id == id)
            : message.Story is { } n ? all.LastOrDefault(j => j.Story == n)
            : null;
        if (job is null) throw (BusinessException)BusinessProblem.NotFound("JobRecord", message.Job ?? message.Story?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "");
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
