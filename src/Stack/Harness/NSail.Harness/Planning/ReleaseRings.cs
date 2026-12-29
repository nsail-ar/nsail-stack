// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Globalization;
using NSail.Harness.Board;
using NSail.Harness.Locks;
using NSail.Harness.Rings;

namespace NSail.Harness.Planning;

// A release that has published a build and not its version yet, with how its product's releases are walked.
// Hotfix: a patch cut from its line's branch, whose ring lives beside the product's open release.
public sealed record RingDue(Issue Release, string Product, RingOptions Ring, ReleaseRun Run, string Version, bool Hotfix)
{
    public string Tag => Run.Last!.Tag;

    // The open stories the release is walked by.
    public IReadOnlySet<int> Stories { get; init; } = new HashSet<int>();

    // Whether all of them are walked (ReleaseIssues.AllWalked): a ring of its own is wanted no more.
    public bool Walked { get; init; }

    // Whether one of them stands at the build, to be walked there; a preview's build always is.
    public bool ToWalk { get; init; }

    // Whether a ring of its own has nothing to show at this build: all of it is walked, or its ring went once it was
    // and what entered the release since is in no build.
    public bool Done => Walked || Run.Left && !ToWalk;
}

// The rings of the releases, kept once a pass by whichever harness of the fleet gets there first: the ring of each
// release at its newest build, and none for a release that is walked or over. What it does is read from the issue's words
// (ReleaseRun) and from Ops' answers alone, both read again under the issue's lock before anything is asked or said:
// a harness that stops between two steps leaves what the next one goes on from, and no two ask at once.
//
// A ring is said up on Ops' `Done` alone. One not up OpsOptions.Rings.Minutes after it was asked for, one that
// failed twice at a build and one Ops refuses by a rule that does not end by itself are a hand's: said with Ops'
// reason, with `hand`, and asked for again once it is lifted. So is one that is taken down in Ops while the issue
// says it is asked for or up: a removal of the harness says the ring gone before it asks for it, so any other is a
// person's. One Ops says nothing of is waited for, with a note.
//
// A ring of its own is on record from before it is asked for until Ops says it is gone, as a lock named for it
// (NameOf), which no sweep releases: a release closed or deleted by a hand is in no read of the open issues, and its
// ring is removed by that record.
public sealed class ReleaseRings(IBoard board, IStoryLock locks, IRings rings, Markers markers, Func<CancellationToken, Task<string>> login, HarnessOptions options, ILogger log, TimeProvider? time = null)
{
    const string Prefix = "ring-";

    // What a release walked on the test environment waits for while another one is walked there.
    internal const string TestTaken = "waits for the test environment";

    // How long a removal that failed is left before it is asked for again.
    internal static readonly TimeSpan Again = TimeSpan.FromMinutes(10);

    readonly TimeProvider _time = time ?? TimeProvider.System;
    readonly ConcurrentDictionary<string, DateTimeOffset> _failed = new();

    HarnessTexts Texts => options.Texts;

    // Whether a named lock is the record of a ring and no job's.
    public static bool IsRecord(string name)
    {
        return name.StartsWith(Prefix, StringComparison.Ordinal);
    }

    public static string NameOf(string product, int release)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{Prefix}{product.ToLowerInvariant()}-{release}");
    }

    static (string Product, int Release)? Recorded(string name)
    {
        var dash = name.LastIndexOf('-');
        return IsRecord(name) && dash > Prefix.Length && int.TryParse(name[(dash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? (name[Prefix.Length..dash], n) : null;
    }

    // What the pass's plan says of each ring.
    public async Task<IReadOnlyList<string>> Keep(IReadOnlyList<RingDue> due, LockHolder holder, CancellationToken ct)
    {
        var notes = new List<string>();
        var done = due.Where(d => Own(d) && d.Done).ToDictionary(d => NameOf(d.Product, d.Release.Number));
        // A ring goes by its record: one an older harness swept is written again.
        foreach (var (name, _) in done.Where(d => d.Value.Run.Since is not null)) await locks.TryAcquire(name, holder, ct);
        var records = await locks.Named(ct);
        foreach (var d in due.OrderBy(d => d.Release.Number))
        {
            if (done.ContainsValue(d))
            {
                if (!d.Walked) notes.Add($"{Named(d)}: its ring comes with its next build");
                continue;
            }
            // The test environment takes one release at a time: the one it was asked for first.
            if (d.Ring.Mode == RingMode.None && due.Where(o => o.Product == d.Product).OrderBy(o => o.Run.Since is null).ThenBy(o => o.Release.Number).First() is var first && first != d)
            {
                notes.Add($"{Named(d)} {TestTaken}, where release #{first.Release.Number} is walked");
                continue;
            }
            await Try(d.Release.Number, async () => notes.Add($"{Named(d)}: {await Stand(d, records, holder, ct)}"));
        }
        foreach (var (name, record) in records)
        {
            if (Recorded(name) is not var (product, release) || due.Any(d => Own(d) && !d.Done && NameOf(d.Product, d.Release.Number) == name)) continue;
            await Try(release, async () =>
            {
                if (await Retire(name, record, product, release, done.GetValueOrDefault(name), holder, ct) is { } note) notes.Add($"the ring of {product}'s release #{release}, which wants none: {note}");
            });
        }
        return notes;

        async Task Try(int release, Func<Task> step)
        {
            try
            {
                await step();
            }
            catch (ProviderException e) when (e.RetryAfter is null)
            {
                log.LogWarning("the ring of release #{Release} is left for the next pass: {Error}", release, e.Message);
            }
        }
    }

    static string Named(RingDue due)
    {
        return $"release #{due.Release.Number}";
    }

    // Whether Ops makes the release a ring of its own.
    static bool Own(RingDue due)
    {
        return due.Ring is { Mode: RingMode.Own, Url: null };
    }

    enum Turn { Wait, Asked, Up, Make, Update, Redo, Failed, Held, Taken }

    // Where the ring stands and what its next step is, in the words of the plan.
    (Turn Turn, string Says) Next(RingDue due, RingAnswer at)
    {
        var (run, tag) = (due.Run, due.Tag);
        var up = run.Ring is { } ring && ring.Tag == tag;
        if (at.Silent) return (Turn.Wait, $"{(up ? $"{run.Ring!.Value.Url} runs `{tag}`" : $"its ring at `{tag}` waits")}{Age(run)} — {at.Reason}");
        if (at.Waits) return (Turn.Wait, $"its ring at `{tag}` waits ({at.Code}){Age(run)}: {Line(at.Reason)}");
        if (at.Code is { } code) return (Turn.Held, $"Ops refuses it ({code})");
        if (Own(due) && (at.State == RingState.Gone || at.Act == RingAct.Remove) && (run.Ring is not null || run.Asked is not null)) return (Turn.Taken, "a hand took its ring down in Ops");
        if (at is { State: RingState.Gone }) return (Turn.Make, $"its ring is asked for at `{tag}`");
        // A telemetry that stops answering for a while takes no ring down.
        if (at.Pending && up && at.Act != RingAct.Remove) return (Turn.Wait, $"{run.Ring!.Value.Url} runs `{tag}`{Age(run)}");
        var limit = TimeSpan.FromMinutes(options.Ops.Rings.Minutes);
        if (at.Pending && at.Act == RingAct.Remove)
        {
            return run.Failed is { } since && !run.Held && _time.GetUtcNow() - since.At >= limit ? (Turn.Held, $"it failed, and its removal stands in {at.State}") : (Turn.Wait, $"its ring is being removed, to be made anew{Age(run)}");
        }
        if (at.Pending)
        {
            if (run.Asked is not { } asked) return (Turn.Asked, $"its ring is on its way to `{tag}` ({at.Act}, {at.State})");
            var waited = _time.GetUtcNow() - asked.At;
            return waited < limit ? (Turn.Wait, $"its ring is on its way to `{tag}` ({at.Act}, {at.State}){Age(run)}")
                : (Turn.Held, $"it was asked for {waited.TotalMinutes:0} minutes ago and stands in {at.Act}, {at.State}");
        }
        if (at is { State: RingState.Failed, Act: RingAct.Remove }) return (Turn.Redo, "its ring is removed, to be made anew");
        if (at is { State: RingState.Failed })
        {
            // Failed once and not asked for since, or a hand's that was lifted: the second try is still to be made.
            if (run.Held || run.Failed?.Tag == tag && run.Asked is null) return (Turn.Redo, $"its ring is asked for once more at `{tag}`");
            return run.Failed?.Tag == tag ? (Turn.Held, "it failed twice") : (Turn.Failed, $"its ring failed at `{tag}`");
        }
        if (at.Version != due.Version) return (Turn.Update, $"its ring is updated to `{tag}`");
        return up ? (Turn.Wait, $"{run.Ring!.Value.Url} runs `{tag}`{Age(run)}") : (Turn.Up, $"its ring runs `{tag}`");
    }

    string Age(ReleaseRun run)
    {
        return run.Since is { } since ? $", {(_time.GetUtcNow() - since).TotalHours:0.0} h since it was asked for" : "";
    }

    static string Line(string? reason)
    {
        var line = (reason ?? "").ReplaceLineEndings(" ").Trim();
        return line.Length > 200 ? $"{line[..200]}…" : line;
    }

    async Task<string> Stand(RingDue due, IReadOnlyDictionary<string, LockHolder> records, LockHolder holder, CancellationToken ct)
    {
        var n = due.Release.Number;
        if (due.Release.Labels.Any(Labels.Held.Contains)) return $"its ring waits for what holds the release{Age(due.Run)}";
        var kept = due.Ring.Url;
        if (kept is not null)
        {
            if (due.Run.Ring is { } ring && ring.Tag == due.Tag) return $"{ring.Url} is its ring";
        }
        else
        {
            var (turn, says) = Next(due, await Read(due, ct));
            // A record an older harness swept is written again.
            if (Own(due) && due.Run.Since is not null && !records.ContainsKey(NameOf(due.Product, n))) await locks.TryAcquire(NameOf(due.Product, n), holder, ct);
            if (turn == Turn.Wait) return says;
        }
        if (!await locks.TryAcquire(n, holder, ct)) return "its ring waits for the job that holds its issue";
        try
        {
            if (await Fresh(due, ct) is not { } now) return "its ring waits: its issue changed since the board was read";
            return kept is null ? await Act(now, holder, ct) : await Up(now, kept, ct);
        }
        finally
        {
            await locks.Release(n, holder, ct);
        }
    }

    // The release as the board says it under the lock; null where the pass's read of it is not true any more.
    async Task<RingDue?> Fresh(RingDue due, CancellationToken ct)
    {
        var n = due.Release.Number;
        if (await Open(n, ct) is not (true, { } labels) || labels.Any(Labels.Held.Contains) || !ReleaseIssues.Is(due.Release with { Labels = labels }, options.Board.ReleaseLabel)) return null;
        var run = ReleaseRun.Read(await board.Comments(n, ct), markers, await login(ct));
        return run is { Published: false, Last.Tag: { } tag } && tag == due.Tag ? due with { Run = run } : null;
    }

    // Whether the issue is open, with its labels; null for one deleted.
    async Task<(bool Open, IReadOnlySet<string> Labels)?> Open(int issue, CancellationToken ct)
    {
        try
        {
            return ((await board.Story(issue, ct)).Open, await board.Labels(issue, ct));
        }
        catch (ProviderException e) when (e.Status is 404 or 410)
        {
            return null;
        }
    }

    // What Ops knows each product by.
    static string Key(RingDue due)
    {
        return due.Product.ToLowerInvariant();
    }

    async Task<RingAnswer> Read(RingDue due, CancellationToken ct)
    {
        return due.Ring.Mode == RingMode.Own ? await rings.Read(Key(due), due.Release.Number, ct) : await rings.ReadTest(Key(due), ct);
    }

    async Task<string> Act(RingDue due, LockHolder holder, CancellationToken ct)
    {
        var n = due.Release.Number;
        var at = await Read(due, ct);
        var (turn, says) = Next(due, at);
        // The test ring's read names the build its last update brought, which a hand may have moved since: only the
        // update's own answer says that it still runs it.
        if (turn == Turn.Up && !Own(due))
        {
            at = await rings.UpdateTest(Key(due), due.Version, ct);
            (turn, says) = Next(due, at);
        }
        switch (turn)
        {
            case Turn.Asked:
                await Say(due, Texts.RingAsked, Markers.RingAsked(due.Tag));
                return says;
            case Turn.Up:
                return await Up(due, Own(due) ? at.Address : options.ProductOf(due.Product)?.Tenant, ct);
            case Turn.Held:
                return await Hold(due, says, at.Reason);
            case Turn.Failed:
                await Say(due, Texts.RingFailed, Markers.RingFailed(due.Tag), ("reason", Quoted(at.Reason)));
                break;
            case Turn.Taken:
                await Say(due, Texts.RingTaken, $"{Markers.RingGone}\n{Markers.RingHeld}");
                await board.AddLabels(n, Labels.Hand);
                log.LogWarning("release #{Release}: its ring was taken down in Ops — said, a hand's", n);
                return $"{says}, and it is made again once `hand` is lifted";
            case Turn.Wait:
                return says;
        }

        // A walk that started on the build before this one ends there: none starts since the issue said this one.
        if (turn == Turn.Update && due.Run.Ring is not null && (await locks.Holders(ct)).Where(h => due.Stories.Contains(h.Key) && h.Value.Kind == nameof(WorkKind.Qa)).Select(h => h.Key).Order().ToList() is { Count: > 0 } walked)
        {
            return $"its ring waits for the walk of {string.Join(", ", walked.Select(s => $"#{s}"))} to go to `{due.Tag}`";
        }

        RingAnswer asked;
        if (!Own(due)) asked = await rings.UpdateTest(Key(due), due.Version, ct);
        else if (turn == Turn.Make)
        {
            await locks.TryAcquire(NameOf(due.Product, n), holder, ct);
            asked = await rings.Make(Key(due), n, due.Version, due.Hotfix, ct);
        }
        // What was never made, or is half removed, takes no update: it goes first, and is made on a later pass.
        else if (at is { State: RingState.Failed, Act: not RingAct.Update })
        {
            var removed = await rings.Remove(Key(due), n, ct);
            return removed.Code is not null && !removed.Waits ? await Hold(due, $"Ops refuses to remove it ({removed.Code})", removed.Reason) : "its ring is removed, to be made anew";
        }
        else asked = await rings.Update(Key(due), n, due.Version, ct);

        if (asked.Silent || asked.Waits) return Next(due, asked).Says;
        if (asked.Code is { } refused) return await Hold(due, $"Ops refuses it ({refused})", asked.Reason);
        await Say(due, Texts.RingAsked, Markers.RingAsked(due.Tag));
        return says;
    }

    async Task<string> Up(RingDue due, string? url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return await Hold(due, "Ops says it is up and names no address", null);
        await Say(due, Texts.RingUp, Markers.ReleaseRing(url, due.Tag), ("url", url));
        log.LogInformation("release #{Release}: its ring runs {Tag}", due.Release.Number, due.Tag);
        return $"{url} runs `{due.Tag}`";
    }

    // The word before the label: one said with no `hand` reads as one a hand lifted, and the ring is asked for again.
    async Task<string> Hold(RingDue due, string why, string? reason)
    {
        await Say(due, Texts.RingHeld, Markers.RingHeld, ("why", why), ("reason", Quoted(reason)));
        await board.AddLabels(due.Release.Number, Labels.Hand);
        log.LogWarning("release #{Release}: its ring does not get to {Tag} ({Why}) — said, a hand's", due.Release.Number, due.Tag, why);
        return $"its ring is a hand's: {why}";
    }

    static string Quoted(string? reason)
    {
        return string.IsNullOrWhiteSpace(reason) ? "" : $"\n\n{Untrusted.Fence(reason)}";
    }

    async Task Say(RingDue due, string text, string marker, params (string Name, object? Value)[] values)
    {
        var said = HarnessTexts.Fill(text, [("ring", due.Ring.Mode == RingMode.Own ? Texts.ReleaseRing : Texts.TestRing), ("tag", due.Tag), .. values]);
        await board.Comment(due.Release.Number, $"{said} {Texts.Signature}\n{marker}");
    }

    // The ring of a release that wants none: its issue is closed or deleted, or is that product's release no more, or
    // published, or its ring has nothing to show (`done`, RingDue.Done) and no newer build is out. Null where it wants it
    // after all, which a pass whose board was read earlier does not know.
    async Task<string?> Retire(string name, LockHolder record, string product, int release, RingDue? done, LockHolder holder, CancellationToken ct)
    {
        if (_failed.TryGetValue(name, out var failed) && _time.GetUtcNow() - failed < Again) return "its removal failed, and is asked for again later";
        if (!await locks.TryAcquire(release, holder, ct)) return "it waits for the job that holds its issue";
        try
        {
            var run = ReleaseRun.None;
            if (await Open(release, ct) is var (open, labels))
            {
                run = ReleaseRun.Read(await board.Comments(release, ct), markers, await login(ct));
                if (open && labels.Contains(options.Board.ReleaseLabel ?? "") && run is { Last: not null, Published: false } && ReleaseIssues.ProductOf(labels, ReleaseIssues.Products(options)) is { } worn
                    && worn.Equals(product, StringComparison.OrdinalIgnoreCase) && options.RingOf(worn) is { Mode: RingMode.Own, Url: null })
                {
                    if (done is null || done.Tag != run.Last.Tag) return null;
                    if (labels.Any(Labels.Held.Contains)) return "it waits for what holds the release";
                }
            }
            var at = await rings.Read(product, release, ct);
            if (at is { State: not null, Pending: false } and not { State: RingState.Gone })
            {
                if (at is { State: RingState.Failed, Act: RingAct.Remove })
                {
                    log.LogWarning("the ring of {Product}'s release #{Release} was not removed, and is asked for again: {Reason}", product, release, Line(at.Reason));
                    _failed[name] = _time.GetUtcNow();
                }
                await Gone();
                at = await rings.Remove(product, release, ct);
            }
            if (at.State != RingState.Gone) return at.Silent ? at.Reason : at.Code is { } code ? $"Ops refuses its removal for now ({code})" : $"it is being removed ({at.Act}, {at.State})";
            await Gone();
            await locks.Release(name, record, ct);
            _failed.TryRemove(name, out _);
            log.LogInformation("the ring of {Product}'s release #{Release} is gone", product, release);
            return null;

            // Said before the removal is asked for: a ring the issue says is up and Ops is removing is a person's doing.
            async Task Gone()
            {
                if (run.Since is null) return;
                await board.Comment(release, $"{Texts.RingGone} {Texts.Signature}\n{Markers.RingGone}");
                run = run with { Since = null };
            }
        }
        finally
        {
            await locks.Release(release, holder, ct);
        }
    }
}
