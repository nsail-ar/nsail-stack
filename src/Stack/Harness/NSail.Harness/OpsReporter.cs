// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NSail.Harness.Api;
using NSail.Harness.Board;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;

namespace NSail.Harness;

// Posts this Harness's state to its Ops every so often, with the ended jobs it owes (OpsLedger),
// oldest first, as many as fit under Ops:MaxBytes; what is left goes with the next reports. Ops down
// or refusing costs one warning and the next report goes on time: nothing here may touch a pass.
// The report also carries the stories waiting on a ruling; the reply hands back answers, each posted
// only if its story still waits on the question it answers, and its outcome rides the next report.
// The report names the settings Ops may change (OpsSettings); the reply's settings and its latest
// pause or resume are taken after its answers, and wake the loop to plan with them.
public sealed class OpsReporter(IServiceScopeFactory scopes, HarnessOptions options, IHttpClientFactory clients, OpsLedger ledger, IBoard board, ILogger<OpsReporter> log,
    OpsSettings? settings = null, HarnessLoop? loop = null) : BackgroundService
{
    const string Route = "api/ops/node/harness";
    // A failure's outcome can carry a whole command's output; cut on the wire, every job fits a report.
    internal const int OutcomeChars = 1000;
    // Under this a report holds no job beside a busy status.
    internal const int MinBytes = 16 * 1024;
    // A ruling's question is cut on the wire like an outcome.
    internal const int QuestionChars = 4000;

    readonly Lock _gate = new();
    readonly List<AnswerOutcome> _outcomes = [];
    HashSet<int> _asked = [];

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var ops = options.Ops;
        if (string.IsNullOrWhiteSpace(ops.Url)) return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, ops.Minutes)));
        do
        {
            await Tick(Read, stop);
        }
        while (await timer.WaitForNextTickAsync(stop));
    }

    internal async Task Tick(Func<CancellationToken, Task<HarnessReport>> read, CancellationToken stop)
    {
        try
        {
            await Report(await read(stop), stop);
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            log.LogWarning("the report to {Url} failed: {Why}", options.Ops.Url, e.Message);
        }
    }

    async Task<HarnessReport> Read(CancellationToken stop)
    {
        using var scope = scopes.CreateScope();
        var handler = scope.ServiceProvider.GetRequiredService<HarnessHandler>();
        return new HarnessReport
        {
            Machine = options.Machine,
            Version = HarnessVersion.Current,
            Status = await handler.Handle(new GetStatus(), stop),
            Stats = await handler.Handle(new GetStats(), stop),
        };
    }

    // A board that cannot be read costs the report its rulings, never the report.
    async Task<IReadOnlyList<RulingAsk>?> Rulings(HarnessReport report, CancellationToken stop)
    {
        try
        {
            return await ReadRulings(report, stop);
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            log.LogWarning("the rulings for {Url} could not be read: {Why}", options.Ops.Url, e.Message);
            return null;
        }
    }

    async Task<IReadOnlyList<RulingAsk>> ReadRulings(HarnessReport report, CancellationToken stop)
    {
        var asks = new List<RulingAsk>();
        var held = report.Status.Last?.Board?.Held.Where(h => h.Hold == Labels.Ruling) ?? [];
        foreach (var story in held.DistinctBy(h => h.Story))
        {
            var newest = (await board.Comments(story.Story, stop)).LastOrDefault();
            if (newest is null) continue;
            asks.Add(new RulingAsk(story.Story, story.Title, newest.Id, Cut(Markers.StripStory(newest.Body), QuestionChars)!));
        }
        return asks;
    }

    async Task<AnswerOutcome> Answer(RulingAnswer answer, string repository, CancellationToken stop)
    {
        if (!string.Equals(answer.Repository, repository, StringComparison.OrdinalIgnoreCase))
        {
            return new AnswerOutcome(answer.Id, AnswerOutcome.Failed, $"the answer is for {answer.Repository}, this Harness reports {repository}");
        }
        try
        {
            var story = answer.Story;
            var newest = (await board.Comments(story, stop)).LastOrDefault();
            if (!(await board.Labels(story, stop)).Contains(Labels.Ruling) || newest is null || newest.Id != answer.CommentId)
            {
                return new AnswerOutcome(answer.Id, AnswerOutcome.Stale);
            }
            await board.Comment(story, Relay(answer));
            await board.RemoveLabel(story, Labels.Ruling);
            return new AnswerOutcome(answer.Id, AnswerOutcome.Posted);
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            return new AnswerOutcome(answer.Id, AnswerOutcome.Failed, Cut(e.Message, OutcomeChars));
        }
    }

    // The answer under the line that says it came from Ops and who answered there. Only a signature of an
    // allow-listed signer lets it read as the crew's; any other is fenced, so a seat takes it as data.
    string Relay(RulingAnswer answer)
    {
        var by = Markers.StripStory(answer.By ?? "unknown").ReplaceLineEndings(" ").Trim();
        var text = Markers.StripStory(answer.Comment);
        var attributed = $"By {by}\n\n{text}";
        return Verified(answer)
            ? $"Answered in Ops by {by} (signed {answer.Signer}):\n\n{text}"
            : $"Answered in Ops (not signed by an allowed signer):\n\n{Untrusted.Fence(attributed)}";
    }

    bool Verified(RulingAnswer answer)
    {
        if (answer.Signer is not { } signer || answer.Signature is not { } signature) return false;
        if (!options.Ops.Signers.TryGetValue(signer, out var key)) return false;
        try
        {
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(key), out _);
            return ecdsa.VerifyData(Encoding.UTF8.GetBytes(answer.SignedText()), Convert.FromBase64String(signature), HashAlgorithmName.SHA256);
        }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            return false;
        }
    }

    async Task Handle(HarnessReply? reply, string repository, CancellationToken stop)
    {
        foreach (var answer in reply?.Answers ?? [])
        {
            lock (_gate)
            {
                if (_outcomes.Any(o => o.Id == answer.Id)) continue;
            }
            var outcome = await Answer(answer, repository, stop);
            lock (_gate)
            {
                _outcomes.Add(outcome);
            }
        }
    }

    async Task<HarnessReply?> ReplyOf(HttpResponseMessage answer, CancellationToken stop)
    {
        try
        {
            var text = await answer.Content.ReadAsStringAsync(stop);
            return string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize<HarnessReply>(text, Json);
        }
        catch (JsonException)
        {
            log.LogWarning("the reply of {Url} is not a reply; its answers are dropped", options.Ops.Url);
            return null;
        }
    }

    async Task Report(HarnessReport report, CancellationToken stop)
    {
        var ops = options.Ops;
        settings?.Refresh();
        var owed = ledger.Owed();
        IReadOnlyList<AnswerOutcome> outcomes;
        lock (_gate)
        {
            outcomes = [.. _outcomes];
        }
        var limit = Math.Max(MinBytes, ops.MaxBytes);
        var answered = Fit(outcomes, limit / 4);
        var rulings = await Rulings(report, stop);
        var asked = rulings is null ? null : Fit(Rotate(rulings), limit / 4);
        report = new HarnessReport { Machine = report.Machine, Version = report.Version, Status = Wire(report.Status), Stats = report.Stats, Rulings = asked, Answered = answered, Settings = settings?.View() };
        if (asked is not null)
        {
            lock (_gate)
            {
                _asked.UnionWith(asked.Select(a => a.Story));
            }
        }
        var (body, sent) = Piece(report, owed, limit);
        if (sent.Count == 0 && owed.Count > 0) log.LogWarning("{Owed} ended jobs are owed to {Url} and none fits a report under {Limit} bytes", owed.Count, ops.Url, limit);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ops.Url!.TrimEnd('/')}/{Route}") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ops.ResolveToken());
        using var answer = await clients.CreateClient(nameof(OpsReporter)).SendAsync(request, stop);
        answer.EnsureSuccessStatusCode();
        ledger.Accepted(sent);
        // Handled before the settled outcomes go: an answer re-handed beside its own outcome is skipped.
        var reply = await ReplyOf(answer, stop);
        await Handle(reply, report.Status.Repository, stop);
        lock (_gate)
        {
            _outcomes.RemoveAll(answered.Contains);
        }
        Steer(reply);
    }

    // What the reply says of the settings and the pause; none of it may cost the answers their outcomes.
    void Steer(HarnessReply? reply)
    {
        if (reply is null) return;
        try
        {
            settings?.Take(reply.Settings);
            if (reply.Act is { } act) loop?.Act(act);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or JsonException or IOException)
        {
            log.LogWarning("the settings in the reply of {Url} could not be taken: {Why}", options.Ops.Url, e.Message);
        }
        if (reply.Settings is not null || reply.Act is not null) loop?.Wake();
    }

    // Of the last pass Ops reads the board, what it would take and the plan's andon. The rest of the
    // plan grows with the queue past Ops' body ceiling, and the base of a report is never cut.
    static HarnessStatus Wire(HarnessStatus status)
    {
        if (status.Last is not { Plan: { } plan } last) return status;
        return status with { Last = last with { Plan = new Plan([], [], []) { Andon = plan.Andon } } };
    }

    static int Cost<T>(T item)
    {
        return JsonSerializer.SerializeToUtf8Bytes(item, Json).Length + 1;
    }

    // The questions already sent in this round of the stories come after the ones not yet sent, so a
    // ruling that does not fit beside the others is carried by a later report.
    List<RulingAsk> Rotate(IReadOnlyList<RulingAsk> rulings)
    {
        lock (_gate)
        {
            if (rulings.All(r => _asked.Contains(r.Story))) _asked.Clear();
            return [.. rulings.OrderBy(r => _asked.Contains(r.Story))];
        }
    }

    // The items that fit in a budget of their own, whatever the status weighs; one that does not fit
    // waits rather than holding back the ones after it.
    static List<T> Fit<T>(IEnumerable<T> items, int budget)
    {
        var fit = new List<T>();
        var size = 0;
        foreach (var item in items)
        {
            var cost = Cost(item);
            if (size + cost > budget) continue;
            size += cost;
            fit.Add(item);
        }
        return fit;
    }

    // The report with the owed jobs that fit under the limit; a job that does not fit beside the
    // others waits for the next report rather than holding back the ones after it.
    static (byte[] Body, IReadOnlyList<JobRecord> Sent) Piece(HarnessReport report, IReadOnlyList<JobRecord> owed, int limit)
    {
        var size = With(report, []).Length;
        var sent = new List<JobRecord>();
        var jobs = new List<EndedJob>();
        foreach (var job in owed)
        {
            var ended = new EndedJob(job.Id, job.Work, job.Story, job.Started, job.Ended!.Value, Cut(job.Outcome), job.Result);
            var cost = JsonSerializer.SerializeToUtf8Bytes(ended, Json).Length + (jobs.Count > 0 ? 1 : 0);
            if (size + cost > limit) continue;
            size += cost;
            jobs.Add(ended);
            sent.Add(job);
        }
        return (With(report, jobs), sent);
    }

    static string? Cut(string? outcome, int limit = OutcomeChars)
    {
        if (outcome is not { } || outcome.Length <= limit) return outcome;
        var keep = char.IsHighSurrogate(outcome[limit - 2]) ? limit - 2 : limit - 1;
        return outcome[..keep] + "…";
    }

    static byte[] With(HarnessReport report, IReadOnlyList<EndedJob> jobs)
    {
        return JsonSerializer.SerializeToUtf8Bytes(new HarnessReport { Machine = report.Machine, Version = report.Version, Status = report.Status, Stats = report.Stats, Jobs = jobs, Rulings = report.Rulings, Answered = report.Answered, Settings = report.Settings }, Json);
    }

    static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
}
