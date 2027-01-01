// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NSail.Harness.Agents;
using NSail.Harness.Lanes;
using NSail.Harness.Planning;
using NSail.Harness.Workers;

namespace NSail.Harness.Jobs;

// A QA walk of one Released story in a fresh browser on its product's test tenant. The harness lays
// down what the walker needs (the story with its whole thread, its PRs and files, and which build each tenant runs) and the Test worker's seat walks it through the worker's MCP servers, writing its
// verdict — `VERDICT: <word>` on the first line, the report under it. A story whose code its tenant
// does not run yet is not walked. The verdict is the job's event; what each does on the board is the
// worker's (WorkerTypes). A worker that names a Command instead runs it, and its command writes the
// verdict to qa/verdicts/<story>.md under HARNESS_TEMP.
public sealed class QaJob(WorkItem item, JobContext ctx, JobHistory history, HttpMessageHandler? tenants = null) : IJob
{
    public WorkItem Item { get; } = item;

    const string Out = ".qa";

    const string NoBrowser = "is not installed; expected executable at";

    public async Task<JobOutcome> Run(int slot, string logPath, CancellationToken ct)
    {
        // The board may have moved since the plan: a story no longer where a walk takes it is left.
        if (Item.Story is { } n && await ctx.Board.StageOf(n, ct) is var stage && stage is not (Stages.Released or Stages.Qa))
        {
            return new JobOutcome($"in {stage} now — not walked", Idle: true);
        }
        // A doubt said on the board holds its story on every harness, one that never walked it or restarted since included.
        if (Item.Story is { } held && Holds(await Doubts(held, ct), DateTimeOffset.UtcNow) is { } until)
        {
            return new JobOutcome($"held by a doubt until {Instant(until)} — not walked", Idle: true, HeldUntil: until);
        }
        var step = ctx.StepOf(Item);
        return step.Command is null ? await Walk(Item.Story!.Value, slot, logPath, step, ct) : await Script(slot, logPath, step, ct);
    }

    async Task<JobOutcome> Walk(int n, int slot, string logPath, JobStep step, CancellationToken ct)
    {
        var started = DateTimeOffset.UtcNow;
        if ((await ctx.Board.Labels(n, ct)).Contains(Labels.NoWalk))
        {
            return new JobOutcome("not walked: no-walk", Event: "NotApplicable", Report: $"{ctx.Texts.NoWalk} {ctx.Texts.Signature}");
        }
        var dir = await ctx.Workspace.Prepare(slot);
        await using var w = new StreamWriter(logPath, append: true) { AutoFlush = true };
        await w.WriteLineAsync($"== walk {ctx.Names.Ref(n)} on {ctx.Options.Machine} slot {slot}");
        await ctx.Workspace.Fetch(dir, prune: false, "+refs/tags/*:refs/tags/*");
        await ReleaseJob.Sight(ctx.Repos, dir);

        var (labels, rings) = await ReleaseRing.Of(ctx, n, await ctx.Board.Labels(n, ct), ct);
        var product = ProductOf(labels, ctx.Options.Products);
        if (product is null) return new JobOutcome("no product to walk it on (Harness:Products)", Idle: true);
        var merge = (await ctx.LandingOf(n, ct))?.Sha;
        var lines = await ctx.Repos.OnLines(n, ctx.Names, ct);
        // The lane's environment carries the walker's sign-in, which a tenant that tells its build only to a signed-in caller is asked with.
        var env = await ctx.LaneEnv(started.AddMinutes(step.Minutes), Item, step, ct);
        var live = new List<(ProductOptions Product, WalkTarget Target, string? Tag, string Answer)>();
        foreach (var p in ctx.Options.Products.Values)
        {
            var target = new WalkTarget(p, rings.GetValueOrDefault(p));
            if (target.Ring is { } ring) await w.WriteLineAsync($"{p.Name} is walked on the ring of release {ctx.Names.Ref(ring.Release)}, {ring.Url}");
            var (tag, why) = await LiveBuilds.Tag(dir, target, env, tenants, ct);
            if (why is not null) await w.WriteLineAsync($"{p.Name} says no build: {why}");
            if (p.Live.TagOnly) await w.WriteLineAsync($"{p.Name} read at {(target.Ring is null ? "newest tag" : "the build its ring was given")} (no header)");
            live.Add((p, target, tag, await LiveBuilds.LiveIn(dir, merge, tag, lines)));
        }
        // A story of two products is live when both run it: the walker would find the other one missing and spend the walk saying so.
        var behind = Behind(live.Select(l => (l.Product, l.Answer)), product, labels);
        if (behind is not null)
        {
            var tag = live.First(l => l.Product == behind).Tag;
            await w.WriteLineAsync($"{ctx.Names.Ref(n)} — not live on {behind.Name} yet (it runs {tag ?? "nothing it says"}), not walked");
            return new JobOutcome($"walked: NotLive", Event: "NotLive", Report: "");
        }
        // The check above reads the product the board names; a walker goes where the story's thread sends it, and
        // one that found that tenant behind said so of these builds. Until one of them changes the answer is the same.
        var builds = LiveBuilds.Builds(ctx.Options, p => live.First(l => l.Product == p).Tag);
        if (StoodNotLive(history.Jobs(), n, builds))
        {
            await w.WriteLineAsync($"{ctx.Names.Ref(n)} — a walker found it not live on these builds ({builds}) and none has changed, not walked");
            return new JobOutcome($"walked: NotLive", Event: "NotLive", Report: "");
        }

        // The QA column is what is being walked: the story enters it here and leaves it by its verdict. A walk that
        // gave none (a doubt, a dead walker, the quota wall) puts it back where it waits its turn.
        await ctx.Board.SetStage(n, Stages.Qa, ct);
        JobOutcome? ended = null;
        try
        {
            ended = await Seated();
            return ended;
        }
        finally
        {
            if (!LeavesQa(ended) && !ctx.Lost(Item))
            {
                await ctx.Board.TrySetStage(n, Stages.Released, ctx.Logs.CreateLogger<QaJob>(), CancellationToken.None);
            }
        }

        async Task<JobOutcome> Seated()
        {
            // A walk's out folder is its own: an earlier walk's shots would be attached as this one's.
            var outDir = Path.Combine(dir, Out);
            await ctx.Remove(outDir, ct);
            var shots = Path.Combine(outDir, "shots");
            Directory.CreateDirectory(shots);
            var dossier = new StoryDossier(ctx, history);
            await dossier.WriteStory(n, outDir, ct);
            await dossier.WritePrs(n, outDir, ct);

            await ctx.Prepare(dir, env, w, ct);
            var mcp = Path.Combine(outDir, "mcp.json");
            await File.WriteAllTextAsync(mcp, McpConfig(step.Worker.Mcp, shots, live.Select(l => l.Target.At.Tenant)), ct);

            var accounts = string.Join('\n', live.Select(l => l.Target.At).Select(p =>
                $"{p.Name}: {p.Tenant} — user `{Value(env, p.UserVariable)}`, password `{Value(env, p.PasswordVariable)}`"));
            var lives = string.Join('\n', live.Select(l => l.Target.Ring is not null
                ? $"{l.Product.Name}'s release under test runs {l.Tag ?? "unknown"} at {l.Target.At.Tenant}: this story is in it: {l.Answer}"
                : l.Product.Live.TagOnly
                ? $"{l.Product.Name} test does not say which build it serves; its newest cut is {l.Tag ?? "unknown"}: this story is in it: {l.Answer}"
                : $"{l.Product.Name} test runs {l.Tag ?? "unknown"}: this story is in it: {l.Answer}"));
            var seat = step.Agent ?? throw new InvalidOperationException($"{step.Worker} names no seat");
            var prompt = await SeatPrompt.Read(dir, seat, new Dictionary<string, string>
            {
                ["ISSUE"] = n.ToString(CultureInfo.InvariantCulture),
                ["STORY"] = ctx.Names.Ref(n),
                ["OUT"] = Out,
                ["PRODUCT"] = product.Name,
                ["TENANTS"] = accounts,
                ["LIVE"] = lives,
                ["TREE"] = dir,
            }, ct);

            var tools = step.Worker.Mcp.Keys.Select(k => $"mcp__{k}__*").Concat(step.Worker.Tools).ToList();
            // The agent opens this same log to append to it, and a second writer is refused while this one is open.
            await w.DisposeAsync();
            var result = await ctx.RunSeat(new AgentRun(
                prompt, dir, ctx.ModelOf(labels, seat),
                Access: AgentAccess.Walker,
                MaxTurns: 200,
                Timeout: TimeSpan.FromMinutes(step.Minutes),
                Env: ctx.SeatEnv(env),
                LogPath: logPath,
                Marketplace: dir,
                Mcp: mcp,
                Tools: tools), ct, n);
            // A walker whose browser is not there still writes a verdict from the story alone: the walk is void, and loud.
            if (File.Exists(logPath) && Browserless(File.ReadLines(logPath), step.Worker.Mcp.Keys))
            {
                await File.AppendAllTextAsync(logPath, $"{ctx.Names.Ref(n)} — the walker had no browser: walk void{Environment.NewLine}", ct);
                return new JobOutcome("walk void: the walker's browser is not installed on this machine (npx @playwright/mcp install-browser chromium)", Event: "NoVerdict", Failed: true, Report: "");
            }
            var quota = result.QuotaRefused ? result.QuotaUntil ?? DateTimeOffset.UtcNow.AddHours(1) : (DateTimeOffset?)null;

            // A walker that answered its report instead of writing it: its final message is the report.
            var reportFile = Path.Combine(outDir, "report.md");
            var text = File.Exists(reportFile) ? await File.ReadAllTextAsync(reportFile, ct) : FromVerdict(result.Result);
            // The walker's API ended the walk, not the story: the loop ends the job on the provider, and it is walked again
            // after the backoff. One whose process left no result is a walk with no verdict, as for a reviewer.
            if (text.Length == 0 && result.ApiFailure is { Exit: null } failure)
            {
                await ctx.ProviderEnded(n, Markers.FailedApi, HarnessTexts.Fill(ctx.Texts.WalkProviderEnded, ("machine", ctx.Options.Machine), ("why", failure.Said)), ct);
                throw new AgentApiException(failure, result.Result);
            }
            var why = text.Length > 0 ? "" : result.TimedOut ? "El walker no terminó a tiempo." : result.TurnsSpent ? "El walker gastó todos sus turnos." : $"El walker terminó sin reporte (exit {result.ExitCode}).";
            var (evt, report) = Verdict(text.Length > 0 ? text : why);
            report = $"{report}\n\n{await Evidence(n, dir, shots, started, ct)}\n\nLog: {Path.GetFileName(logPath)} on {ctx.Options.Machine}".Trim();
            if (quota is not null && evt == "NoVerdict") return new JobOutcome("walk stopped at the quota wall", quota);
            if (evt is "Bug" && await Before(n, WorkerTypes.QaBugMarker, ct)) evt = "BugAgain";
            DateTimeOffset? hold = null;
            if (evt is "Doubt") (evt, report, hold) = await Doubted(n, text, report, ct);
            return new JobOutcome(evt == "NotLive" ? $"{Walked}NotLive{At}{builds}" : $"{Walked}{evt}{UntilOf(hold)}", quota, Event: evt, Failed: evt == "NoVerdict", Report: report, HeldUntil: hold, OutOfTime: text.Length == 0 && result.TimedOut);
        }
    }

    static readonly Dictionary<string, string> Media =new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".gif"] = "image/gif", [".webp"] = "image/webp",
        [".webm"] = "video/webm", [".mp4"] = "video/mp4",
    };

    // The walk's shots attached to the board, in their names' order, as the comment shows them; a
    // board that keeps no attachments, or a shot it refused, is named by its path instead.
    internal async Task<string> Evidence(int n, string dir, string shots, DateTimeOffset started, CancellationToken ct)
    {
        // Every image or video under the out folder, and any the walk left at the tree's root: the
        // browser resolves a bare file name against its working directory, not its output folder.
        var files = Directory.EnumerateFiles(Path.GetDirectoryName(shots)!, "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(dir).Where(f => File.GetLastWriteTimeUtc(f) >= started.UtcDateTime))
            .Where(f => Media.ContainsKey(Path.GetExtension(f)))
            .OrderBy(Path.GetFileName, StringComparer.Ordinal).Take(20).ToList();
        if (files.Count == 0) return "";
        var lines = new List<string> { "**Capturas**", "" };
        foreach (var file in files)
        {
            var name = Path.GetFileName(file);
            Uri? url = null;
            try
            {
                await using var content = File.OpenRead(file);
                url = await ctx.Board.Attach(n, name, content, Media[Path.GetExtension(file)], ct);
            }
            catch (Exception e) when (e is IOException or ProviderException or HttpRequestException)
            {
                ctx.Logs.CreateLogger<QaJob>().LogWarning("#{Story}: {File} was not attached to the board — the report names its path instead: {Error}", n, name, e.Message);
            }
            var video = Media[Path.GetExtension(file)].StartsWith("video/", StringComparison.Ordinal);
            lines.Add(url is null ? $"- `{file}`" : video ? url.ToString() : $"![{Path.GetFileNameWithoutExtension(name)}]({url})");
            lines.Add("");
        }
        return string.Join('\n', lines).TrimEnd();
    }

    // Whether a browser tool's own result says its browser is not installed. Only the stream's objects
    // are read — a result tied through its tool_use_id to a `mcp__<server>__` call, whatever its
    // is_error says — since the thread the walker reads can quote an earlier walk's failure.
    internal static bool Browserless(IEnumerable<string> log, IEnumerable<string> servers)
    {
        var prefixes = servers.Select(k => $"mcp__{k}__").ToList();
        var browser = new HashSet<string>(StringComparer.Ordinal);
        var failed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in log)
        {
            var t = line.Trim();
            if (t.Length == 0 || t[0] != '{') continue;
            JsonElement o;
            try
            {
                using var doc = JsonDocument.Parse(t);
                o = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                continue;
            }
            if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object) continue;
            if (!message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) continue;
            foreach (var c in content.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object) continue;
                var kind = Str(c, "type");
                if (kind == "tool_use" && Str(c, "id") is { } id && Str(c, "name") is { } name && prefixes.Any(p => name.StartsWith(p, StringComparison.Ordinal)))
                {
                    browser.Add(id);
                }
                if (kind == "tool_result" && Str(c, "tool_use_id") is { } answers && c.TryGetProperty("content", out var result) && Strings(result).Any(s => s.Contains(NoBrowser, StringComparison.Ordinal)))
                {
                    failed.Add(answers);
                }
            }
        }
        return failed.Overlaps(browser);
    }

    static string? Str(JsonElement o, string name)
    {
        return o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    static IEnumerable<string> Strings(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.String)
        {
            yield return e.GetString()!;
        }
        else if (e.ValueKind == JsonValueKind.Array)
        {
            foreach (var s in e.EnumerateArray().SelectMany(Strings)) yield return s;
        }
        else if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var s in e.EnumerateObject().SelectMany(p => Strings(p.Value))) yield return s;
        }
    }

    // A walk that could not be made (the tenant down, the tools failed) is tried again on its own,
    // longer clock: each try spends a walker.
    public static readonly TimeSpan DoubtRecheck = TimeSpan.FromHours(1);

    const string Walked = "walked: ";

    // What follows a doubt's event in its job's outcome when it holds its story: the instant it holds it until.
    const string HeldTo = " until ";

    // What follows a walker's own NotLive in its job's outcome: the builds it was said of.
    const string At = " at ";

    // Whether the last walk of the story a walker made here ended NotLive of these builds; a tenant that says
    // none now has not changed the one it said then.
    internal static bool StoodNotLive(IEnumerable<JobRecord> jobs, int story, string builds)
    {
        var last = jobs.Where(j => j.Story == story && j is { Seated: true, Ended: not null, Outcome: not null } && j.Outcome.StartsWith(Walked, StringComparison.Ordinal))
            .MaxBy(j => j.Ended);
        const string notLive = $"{Walked}NotLive{At}";
        if (last?.Outcome is not { } outcome || !outcome.StartsWith(notLive, StringComparison.Ordinal)) return false;
        var then = outcome[notLive.Length..].Split(' ');
        var now = builds.Split(' ');
        return then.Length == now.Length && then.Zip(now).All(b => b.First == b.Second || b.Second == LiveBuilds.Unsaid);
    }

    // The event a walk's outcome names: its first word.
    static string EventOf(string outcome)
    {
        var word = outcome[Walked.Length..];
        var end = word.IndexOf(' ');
        return end < 0 ? word : word[..end];
    }

    // What this machine's own record says of its walks, for a harness that just started: the stories
    // it walked and when, and the ones a doubt or a NotLive left to be tried again and until when. Without
    // it a restart forgets the clocks and walks everything again at once.
    internal static (Dictionary<int, DateTimeOffset> Walked, Dictionary<int, DateTimeOffset> Again, Dictionary<int, DateTimeOffset> NotLive) Remembered(IEnumerable<JobRecord> jobs)
    {
        var walked = new Dictionary<int, DateTimeOffset>();
        var again = new Dictionary<int, DateTimeOffset>();
        var notLive = new Dictionary<int, DateTimeOffset>();
        foreach (var job in jobs.Where(j => j is { Story: not null, Ended: not null, Outcome: not null } && j.Outcome.StartsWith(Walked, StringComparison.Ordinal)).OrderBy(j => j.Ended))
        {
            var n = job.Story!.Value;
            var outcome = new JobOutcome(job.Outcome!, Event: EventOf(job.Outcome!));
            walked.Remove(n);
            again.Remove(n);
            notLive.Remove(n);
            if (WaitsForTheCut(outcome))
            {
                walked[n] = job.Ended!.Value;
            }
            else if (outcome.Event == "NotLive")
            {
                notLive[n] = job.Ended!.Value + DoubtRecheck;
            }
            else
            {
                again[n] = HeldIn(job.Outcome!) ?? job.Ended!.Value + DoubtRecheck;
            }
        }
        return (walked, again, notLive);
    }

    // Whether a walk keeps its story until the next cut: every verdict but NotLive and Doubt does, and a
    // command that ran and wrote none. An ending that walked nothing (the story left the walks, the quota
    // wall) keeps nothing.
    internal static bool WaitsForTheCut(JobOutcome outcome)
    {
        return outcome.Event is null ? !outcome.Quiet : outcome.Event is not ("NotLive" or "Doubt");
    }

    // Whether a walk's verdict moves its story out of QA by itself (WorkerTypes, Test): any other ending moves nothing.
    internal static bool LeavesQa(JobOutcome? outcome)
    {
        return outcome?.Event is "Ok" or "NotApplicable" or "Bug" or "BugAgain";
    }

    // The product a story is walked on: the one its labels name, else the default.
    internal static ProductOptions? ProductOf(IReadOnlySet<string> labels, IReadOnlyDictionary<string, ProductOptions> products)
    {
        return products.Values.FirstOrDefault(p => p.Labels.Any(labels.Contains)) ?? products.Values.FirstOrDefault(p => p.Default);
    }

    // The product among those the story names whose tenant does not run it: one whose build holds no
    // merge of it nor a cherry-pick naming one, or one that serves a build it does not say. None: every
    // one of them runs it.
    internal static ProductOptions? Behind(IEnumerable<(ProductOptions Product, string Answer)> live, ProductOptions product, IReadOnlySet<string> labels)
    {
        return live.Where(l => l.Product == product || l.Product.Labels.Any(labels.Contains))
            .FirstOrDefault(l => l.Answer == "no" || (l.Answer == "unknown" && !l.Product.Live.TagOnly)).Product;
    }

    // What a build a tenant names is in git: the commit its build metadata carries (`1.0.0+<sha>`),
    // else its version's tag; none for a local build.
    internal static string? BuildRef(string? build, string tagPrefix)
    {
        if (string.IsNullOrWhiteSpace(build) || build == "dev") return null;
        var plus = build.IndexOf('+');
        return plus >= 0 && build.Length > plus + 7 ? build[(plus + 1)..] : $"{tagPrefix}{build}";
    }

    static string Value(IReadOnlyDictionary<string, string> env, string? name)
    {
        return name is not null && env.TryGetValue(name, out var v) ? v : "";
    }

    // The worker's MCP servers in the CLI's file, each told where its screenshots go and which origins
    // it may open; `{shots}` and `{origins}` in an argument are those.
    internal static string McpConfig(IReadOnlyDictionary<string, CommandOptions> servers, string shots, IEnumerable<string> tenants)
    {
        var origins = string.Join(';', tenants.Where(t => t.Length > 0));
        var named = servers.ToDictionary(s => s.Key, s => new
        {
            command = s.Value.Run,
            args = s.Value.Args.Select(a => a.Replace("{shots}", shots, StringComparison.Ordinal).Replace("{origins}", origins, StringComparison.Ordinal)).ToArray(),
        });
        return JsonSerializer.Serialize(new { mcpServers = named });
    }

    static string FromVerdict(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var at = text.IndexOf("VERDICT:", StringComparison.Ordinal);
        return at < 0 ? "" : text[at..];
    }

    // A doubt said on the story since a hand last lifted a hold, and the instant it holds the story until when it named a horizon.
    internal sealed record SaidDoubt(DateTimeOffset At, DateTimeOffset? Hold);

    static readonly Regex UntilLine = new(@"^Until:\s*(\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(?::\d{2}(?:\.\d+)?)?(?:Z|[+-]\d{2}:\d{2}))(?:\s|$)");

    static readonly Regex HoldLine = new(@"^<!-- qa-hold:(\S+) -->[ \t]*\r?$", RegexOptions.Multiline);

    TimeSpan Cap => TimeSpan.FromHours(ctx.Options.DoubtHoldHours);

    // The horizon a doubt's verdict names: an ISO 8601 instant on an `Until:` line right under the verdict
    // line, with its offset (`Z` for UTC). None when the line is missing or does not read as one.
    internal static DateTimeOffset? Until(string text)
    {
        var lines = Lines(text);
        if (lines.Length < 2 || !lines[0].StartsWith("VERDICT:", StringComparison.Ordinal)) return null;
        var m = UntilLine.Match(lines[1].Trim());
        return m.Success && DateTimeOffset.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at) ? at.ToUniversalTime() : null;
    }

    // How long a doubt holds its story for its horizon: until then, no further than the cap; a horizon
    // already past holds nothing, and the doubt is a plain one.
    internal static DateTimeOffset? Hold(DateTimeOffset? until, DateTimeOffset now, TimeSpan cap)
    {
        if (until is not { } u || u <= now) return null;
        return u < now + cap ? u : now + cap;
    }

    // Whether a doubt is the second since a hand lifted a hold: an earlier doubt whose hold passed is
    // a wait that outlived its horizon, and counts against any; a plain one counts against a plain one
    // only, since a doubt that names its horizon says the wall has its own clock.
    internal static bool Again(IEnumerable<SaidDoubt> earlier, bool horizon, DateTimeOffset now)
    {
        return earlier.Any(d => d.Hold is { } h ? h <= now : !horizon);
    }

    // Until when the newest doubt on the story holds it: its hold, or the doubt's recheck clock from when
    // it was said; none once that passed.
    internal static DateTimeOffset? Holds(IEnumerable<SaidDoubt> doubts, DateTimeOffset now)
    {
        var last = doubts.MaxBy(d => d.At);
        var until = last is null ? (DateTimeOffset?)null : last.Hold ?? last.At + DoubtRecheck;
        return until > now ? until : null;
    }

    // The instant a doubt's comment holds its story until, no further from the comment than the cap.
    internal static DateTimeOffset? HoldOf(Board.StoryComment comment, TimeSpan cap)
    {
        var m = HoldLine.Match(comment.Body);
        if (!m.Success || !DateTimeOffset.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var at)) return null;
        return at < comment.At + cap ? at : comment.At + cap;
    }

    async Task<IReadOnlyList<SaidDoubt>> Doubts(int n, CancellationToken ct)
    {
        var since = await ctx.LastLift(n, ct);
        var login = await ctx.Repo.Login(ct);
        return [.. (await ctx.Board.Comments(n, ct))
            .Where(c => (since is null || c.At > since) && ctx.Markers.Says(c, WorkerTypes.QaDoubtMarker, login))
            .Select(c => new SaidDoubt(c.At, HoldOf(c, Cap)))];
    }

    // A doubt with its horizon still ahead holds the story and says until when, beside the marker every harness reads.
    internal async Task<(string Event, string Report, DateTimeOffset? Hold)> Doubted(int n, string text, string report, CancellationToken ct)
    {
        return Doubted(text, report, await Doubts(n, ct), DateTimeOffset.UtcNow, Cap, ctx.Texts.DoubtHold);
    }

    internal static (string Event, string Report, DateTimeOffset? Hold) Doubted(string text, string report, IEnumerable<SaidDoubt> earlier, DateTimeOffset now, TimeSpan cap, string says)
    {
        var hold = Hold(Until(text), now, cap);
        if (Again(earlier, hold is not null, now)) return ("DoubtAgain", report, null);
        if (hold is not { } h) return ("Doubt", report, null);
        var held = HarnessTexts.Fill(says, ("until", h.UtcDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
        return ("Doubt", $"{held}\n\n{report}\n{WorkerTypes.QaHoldMarker(h)}", h);
    }

    static string Instant(DateTimeOffset at)
    {
        return at.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    static string UntilOf(DateTimeOffset? hold)
    {
        return hold is { } h ? $"{HeldTo}{Instant(h)}" : "";
    }

    // The hold a walk's outcome carries, for a harness that just started.
    static DateTimeOffset? HeldIn(string outcome)
    {
        var at = outcome.IndexOf(HeldTo, StringComparison.Ordinal);
        return at >= 0 && DateTimeOffset.TryParse(outcome[(at + HeldTo.Length)..], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var until) ? until : null;
    }

    // Whether an earlier walk already said the same on this story, since a hand last lifted a hold.
    async Task<bool> Before(int n, string marker, CancellationToken ct)
    {
        var since = await ctx.LastLift(n, ct);
        var login = await ctx.Repo.Login(ct);
        return (await ctx.Board.Comments(n, ct)).Any(c => (since is null || c.At > since) && ctx.Markers.Says(c, marker, login));
    }

    async Task<JobOutcome> Script(int slot, string logPath, JobStep step, CancellationToken ct)
    {
        var dir = await ctx.Workspace.Prepare(slot);
        // Each slot walks in its own corner — run folder, tools, browser port and CLI config — so
        // walks side by side on one machine never touch each other's.
        var root = Path.Combine(ctx.Options.WorkRoot, "qa");
        var temp = Path.Combine(root, $"run-{slot}");
        await ctx.Remove(temp, ct);
        Directory.CreateDirectory(temp);

        var env = await ctx.LaneEnv(DateTimeOffset.UtcNow.AddMinutes(step.Minutes), Item, step, ct);
        env["HARNESS_WORKSPACE"] = dir;
        env["HARNESS_TEMP"] = temp;
        if (Item.Story is { } asked) env["ASKED"] = asked.ToString(CultureInfo.InvariantCulture);
        // The browser tools persist between walks: an install is minutes, a reuse nothing.
        env["PW"] = Path.Combine(root, $"tools-{slot}");
        env["PORT"] = (9222 + slot).ToString(CultureInfo.InvariantCulture);
        env["RUN"] = $"{ctx.Options.PublicUrl} — log {Path.GetFileName(logPath)} on {ctx.Options.Machine}";
        foreach (var (name, value) in await ctx.Agent.ScriptEnvironment($"qa-{slot}", dir, ct)) env[name] = value;

        await using var w = new StreamWriter(logPath, append: true) { AutoFlush = true };
        await w.WriteLineAsync($"== {Item} on {ctx.Options.Machine} slot {slot}");
        var result = await ctx.Run(step.Command!, [], dir, env, TimeSpan.FromMinutes(step.Minutes), w, ct, keep: ctx.Agent.IsSignal);
        var (refused, until) = ctx.Agent.Quota(result.Output);
        var quota = refused ? until ?? DateTimeOffset.UtcNow.AddHours(1) : (DateTimeOffset?)null;
        var ended = result.ExitCode == 0 ? "walked" : $"walk ended {(result.TimedOut ? "by timeout" : $"with exit {result.ExitCode}")}";
        var file = Item.Story is { } s ? Path.Combine(temp, "qa", "verdicts", $"{s}.md") : null;
        if (file is null || !File.Exists(file)) return new JobOutcome(ended, quota, Failed: result.ExitCode != 0, OutOfTime: result.TimedOut);

        var text = await File.ReadAllTextAsync(file, ct);
        var (evt, report) = Verdict(text);
        DateTimeOffset? hold = null;
        if (evt is "Bug" && Item.Story is { } n2 && await Before(n2, WorkerTypes.QaBugMarker, ct)) evt = "BugAgain";
        if (evt is "Doubt" && Item.Story is { } n3) (evt, report, hold) = await Doubted(n3, text, report, ct);
        return new JobOutcome($"{ended}: {evt}{UntilOf(hold)}", quota, Event: evt, Failed: evt == "NoVerdict", Report: report, HeldUntil: hold);
    }

    // The event a verdict file names, and the report under its verdict line. The verdict is the first word
    // after `VERDICT:`, whatever its case and the punctuation around it: what a walker wrote after it on the
    // line opens the report. A word that is none of the verdicts is no verdict.
    public static (string Event, string Report) Verdict(string text)
    {
        var lines = Lines(text);
        var said = lines[0].StartsWith("VERDICT:", StringComparison.Ordinal) ? lines[0]["VERDICT:".Length..].Trim() : "";
        var end = said.IndexOfAny(WordEnds);
        var word = (end < 0 ? said : said[..end]).Trim(Around).ToLowerInvariant();
        var evt = word switch
        {
            "ok" => "Ok",
            "n/a" => "NotApplicable",
            "bug" => "Bug",
            "unwalkable" or "ruling" => "Unwalkable",
            "not-live" => "NotLive",
            "doubt" => "Doubt",
            _ => "NoVerdict",
        };
        var tail = evt == "NoVerdict" || end < 0 ? "" : said[end..].TrimStart(Lead);
        var body = word.Length > 0 ? lines[1..] : lines;
        return (evt, $"{tail}\n{string.Join('\n', body)}".Trim());
    }

    static readonly char[] WordEnds = [' ', '\t', '—', '–'];

    static readonly char[] Around = ['.', ',', ';', ':', '!', '-', '*', '_', '`', '"', '\''];

    static readonly char[] Lead = [.. WordEnds, .. Around];

    // A verdict file's lines from the first that is not blank: the verdict line.
    static string[] Lines(string text)
    {
        var lines = text.Replace("\r", "", StringComparison.Ordinal).Split('\n');
        var first = Array.FindIndex(lines, l => !string.IsNullOrWhiteSpace(l));
        return first <= 0 ? lines : lines[first..];
    }
}
