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
// The report also carries how each product's versions stand, and the stories waiting on a ruling; the reply hands back answers, each posted
// only if its story still waits on the question it answers, and its outcome rides the next report. It
// also hands back the settings Ops changes here and its last pause or resume, which the report names.
public sealed class OpsReporter(IServiceScopeFactory scopes, HarnessOptions options, IHttpClientFactory clients, OpsLedger ledger, IBoard board, OpsSettings settings, HarnessLoop loop, ILogger<OpsReporter> log) : BackgroundService
{
    const string Route = "api/ops/node/harness";
    // A failure's outcome can carry a whole command's output; cut on the wire, every job fits a report.
    internal const int OutcomeChars = 1000;
    // Under this a report holds no job beside a busy status.
    internal const int MinBytes = 16 * 1024;
    // The settings' own fields around their tables and refusals.
    const int SettingsFrame = 200;
    // The name and the brackets the versions ride in.
    const int ReleasesFrame = 20;
    // A ruling's question is cut on the wire like an outcome.
    internal const int QuestionChars = 4000;
    // Times the lift of `ruling` is tried once an answer is posted, and the wait between two.
    internal const int LiftTries = 3;
    internal TimeSpan LiftWait { get; set; } = TimeSpan.FromSeconds(2);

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
            if (settings.Reread()) loop.Reconfigure();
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

    // Every version a release issue names, by product. A board that cannot be read costs the report this, never the report.
    async Task<IReadOnlyList<ProductReleases>?> Releases(CancellationToken stop)
    {
        if (options.Board.ReleaseLabel is not { Length: > 0 } label) return null;
        try
        {
            var prefixes = ReleaseIssues.PrefixesOf(options.Workers.Values.Where(w => string.Equals(w.Type, "Release", StringComparison.OrdinalIgnoreCase)));
            return ReleaseStandings.Of(await board.Labelled(label, stop), prefixes, DateTimeOffset.UtcNow) is { Count: > 0 } standing ? standing : null;
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            log.LogWarning("the releases for {Url} could not be read: {Why}", options.Ops.Url, e.Message);
            return null;
        }
    }

    // The products whose entry fits what is left of the report. One that does not is left out whole: cut to fewer versions
    // it would say of the others that nobody judged them.
    List<ProductReleases>? Carried(IReadOnlyList<ProductReleases>? releases, int budget)
    {
        if (releases is null) return null;
        var fit = Fit(releases, budget);
        foreach (var left in releases.Except(fit)) log.LogWarning("the versions of {Product} do not fit the report to {Url}: it says nothing of them", left.Product, options.Ops.Url);
        return fit.Count > 0 ? fit : null;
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
            if (!(await board.Labels(story, stop)).Contains(Labels.Ruling) || newest is null)
            {
                return new AnswerOutcome(answer.Id, AnswerOutcome.Stale);
            }
            var relay = Relay(answer);
            if (newest.Id == answer.CommentId)
            {
                await board.Comment(story, relay);
            }
            // Its own relay as the story's newest comment is the answer posted and never lifted: the lift alone is owed.
            else if (!Same(newest.Body, relay))
            {
                return new AnswerOutcome(answer.Id, AnswerOutcome.Stale);
            }
            return await Lift(answer, stop);
        }
        catch (Exception e) when (!stop.IsCancellationRequested)
        {
            return new AnswerOutcome(answer.Id, AnswerOutcome.Failed, Cut(e.Message, OutcomeChars));
        }
    }

    // The answer is on the story by now, and its comment is the story's newest: a lift given up at the
    // first refusal leaves the story on `ruling` with every later answer stale.
    async Task<AnswerOutcome> Lift(RulingAnswer answer, CancellationToken stop)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await board.RemoveLabel(answer.Story, Labels.Ruling);
                return new AnswerOutcome(answer.Id, AnswerOutcome.Posted);
            }
            catch (Exception e) when (!stop.IsCancellationRequested)
            {
                if (attempt >= LiftTries) return new AnswerOutcome(answer.Id, AnswerOutcome.Failed, Cut($"the answer was posted, but `ruling` was not lifted: {e.Message}", OutcomeChars));
                await Task.Delay(LiftWait, stop);
            }
        }
    }

    // A board may hand a comment back with other line ends and no blank edges.
    static bool Same(string posted, string relay)
    {
        return string.Equals(posted.ReplaceLineEndings("\n").Trim(), relay.ReplaceLineEndings("\n").Trim(), StringComparison.Ordinal);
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
        var answers = reply?.Answers ?? [];
        var nulls = answers.Count(a => a is null);
        if (nulls > 0) log.LogWarning("{Nulls} of the answers in the reply of {Url} are null; they are skipped", nulls, options.Ops.Url);
        foreach (var answer in answers.Where(a => a is not null))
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

    // A 2xx is Ops' only when its body is a reply: empty, null or a JSON object. A page something in
    // front of Ops answers 2xx with took nothing, and the report failed.
    async Task<HarnessReply?> ReplyOf(HttpResponseMessage answer, CancellationToken stop)
    {
        try
        {
            var text = await answer.Content.ReadAsStringAsync(stop);
            if (string.IsNullOrWhiteSpace(text)) return null;
            using var reply = JsonDocument.Parse(text);
            if (reply.RootElement.ValueKind == JsonValueKind.Null) return null;
            if (reply.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("no object");
            // Each part is read alone: one that cannot be read says nothing, and the others stand.
            return new HarnessReply
            {
                Answers = Part<IReadOnlyList<RulingAnswer>>(reply.RootElement, nameof(HarnessReply.Answers)),
                Settings = Part<IReadOnlyDictionary<string, JsonElement>>(reply.RootElement, nameof(HarnessReply.Settings)),
                SettingsAt = Part<IReadOnlyDictionary<string, DateTimeOffset>>(reply.RootElement, nameof(HarnessReply.SettingsAt)),
                Act = Part<HarnessAct>(reply.RootElement, nameof(HarnessReply.Act)),
            };
        }
        catch (JsonException)
        {
            throw new HttpRequestException($"its {(int)answer.StatusCode} answer ({answer.Content.Headers.ContentType?.ToString() ?? "no content type"}) is not Ops' reply");
        }
    }

    T? Part<T>(JsonElement reply, string name) where T : class
    {
        try
        {
            var part = reply.EnumerateObject().LastOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            return part.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? null : part.Value.Deserialize<T>(Json);
        }
        catch (JsonException)
        {
            log.LogWarning("the {Part} in the reply of {Url} cannot be read; they are dropped", name, options.Ops.Url);
            return null;
        }
    }

    // The settings and the act, after the answers: whatever they carry, the answers are posted.
    void Take(HarnessReply? reply)
    {
        if (settings.Take(reply?.Settings, reply?.SettingsAt)) loop.Reconfigure();
        if (reply?.Act is not { } act || settings.Refuses) return;
        if (string.IsNullOrWhiteSpace(act.Id) || act.Kind is not (HarnessAct.Pause or HarnessAct.Resume))
        {
            if (_badAct != (act.Id, act.Kind)) log.LogWarning("the act {Act} in the reply of {Url} is no pause and no resume; it is dropped", Cut(act.Kind, 50), options.Ops.Url);
            _badAct = (act.Id, act.Kind);
            return;
        }
        loop.Take(act with { Why = Cut(act.Why, PauseHarness.MaxWhy) });
    }

    // The act last said to be none, so the replies that repeat it say nothing more.
    (string? Id, string? Kind)? _badAct;

    async Task Report(HarnessReport report, CancellationToken stop)
    {
        var ops = options.Ops;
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
        var releases = report.Releases ?? await Releases(stop);
        report = new HarnessReport { Machine = report.Machine, Version = report.Version, Status = Wire(report.Status), Stats = report.Stats, Rulings = asked, Answered = answered };
        if (asked is not null)
        {
            lock (_gate)
            {
                _asked.UnionWith(asked.Select(a => a.Story));
            }
        }
        // The settings have a quarter too, what the rest leaves of it, and never the oldest ended job's room.
        var room = limit - With(report, []).Length - SettingsFrame - (owed.Count > 0 ? Cost(Ended(owed[0])) : 0);
        report = Riding(report, [], settings.Report(loop.TakeNewStands, Math.Clamp(room, 0, limit / 4)));
        // The versions come last, in what the settings leave: never in the oldest ended job's room either.
        room = limit - With(report, []).Length - ReleasesFrame - (owed.Count > 0 ? Cost(Ended(owed[0])) : 0);
        report = Riding(report, [], report.Settings, Carried(releases, Math.Clamp(room, 0, limit / 4)));
        var (body, sent) = Piece(report, owed, limit);
        if (sent.Count == 0 && owed.Count > 0) log.LogWarning("{Owed} ended jobs are owed to {Url} and none fits a report under {Limit} bytes", owed.Count, ops.Url, limit);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{ops.Url!.TrimEnd('/')}/{Route}") { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ops.ResolveToken());
        using var answer = await clients.CreateClient(nameof(OpsReporter)).SendAsync(request, stop);
        answer.EnsureSuccessStatusCode();
        var reply = await ReplyOf(answer, stop);
        ledger.Accepted(sent);
        // Handled before the settled outcomes go: an answer re-handed beside its own outcome is skipped.
        await Handle(reply, report.Status.Repository, stop);
        lock (_gate)
        {
            _outcomes.RemoveAll(answered.Contains);
        }
        Take(reply);
    }

    // Of the last pass Ops reads the board, what it would take and the plan's andon. The rest of the
    // plan grows with the queue past Ops' body ceiling, and the base of a report is never cut.
    static HarnessStatus Wire(HarnessStatus status)
    {
        if (status.Last is not { Plan: { } plan } last) return status;
        return status with { Last = last with { Plan = new Plan([], [], []) { Andon = plan.Andon } } };
    }

    internal static int Cost<T>(T item)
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
    internal static List<T> Fit<T>(IEnumerable<T> items, int budget)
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
            var ended = Ended(job);
            var cost = JsonSerializer.SerializeToUtf8Bytes(ended, Json).Length + (jobs.Count > 0 ? 1 : 0);
            if (size + cost > limit) continue;
            size += cost;
            jobs.Add(ended);
            sent.Add(job);
        }
        return (With(report, jobs), sent);
    }

    static EndedJob Ended(JobRecord job)
    {
        return new EndedJob(job.Id, job.Work, job.Story, job.Started, job.Ended!.Value, Cut(job.Outcome), job.Result);
    }

    internal static string? Cut(string? outcome, int limit = OutcomeChars)
    {
        if (outcome is not { } || outcome.Length <= limit) return outcome;
        var keep = char.IsHighSurrogate(outcome[limit - 2]) ? limit - 2 : limit - 1;
        return outcome[..keep] + "…";
    }

    static byte[] With(HarnessReport report, IReadOnlyList<EndedJob> jobs)
    {
        return JsonSerializer.SerializeToUtf8Bytes(Riding(report, jobs, report.Settings, report.Releases), Json);
    }

    static HarnessReport Riding(HarnessReport report, IReadOnlyList<EndedJob> jobs, HarnessSettings? settings, IReadOnlyList<ProductReleases>? releases = null)
    {
        return new HarnessReport { Machine = report.Machine, Version = report.Version, Status = report.Status, Stats = report.Stats, Jobs = jobs, Rulings = report.Rulings, Answered = report.Answered, Settings = settings, Releases = releases };
    }

    static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
}
