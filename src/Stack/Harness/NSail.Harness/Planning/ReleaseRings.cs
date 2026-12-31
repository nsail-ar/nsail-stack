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

    // When the last hold came off the release, where how long its ring waited is asked: time held is no time waiting.
    public DateTimeOffset? Lifted { get; init; }

    public DateTimeOffset Since(DateTimeOffset said)
    {
        return Lifted > said ? Lifted.Value : said;
    }

    // Every story one of its builds brought, of another version its milestone named before too: a walk of any may be on the ring.
    public IReadOnlySet<int> OnRing => Stories.Concat(Run.Past.Concat(Run.Builds).SelectMany(b => b.Shipped ?? [])).ToHashSet();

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
// person's. One that waits for what ends by itself is waited for, with a note, and past Long said once on the issue.
//
// A ring of its own is on record from before it is asked for until Ops says it is gone, as a lock named for it
// (NameOf), which no sweep releases: a release closed or deleted by a hand is in no read of the open issues, and its
// ring is removed by that record.
public sealed class ReleaseRings(IBoard board, IStoryLock locks, IRings rings, Markers markers, Func<CancellationToken, Task<string>> login, HarnessOptions options, ILogger log, TimeProvider? time = null)
{
    const string Prefix = "ring-";

    // What a release walked on the test environment waits for while another one is walked there.
    internal const string TestTaken = "waits for the test environment";

    // How long a removal that failed is left before it is asked for again. One that makes way for a ring made anew is
    // a hand's once it failed for OpsOptions.Rings.Minutes.
    internal static readonly TimeSpan Again = TimeSpan.FromMinutes(10);

    // The most one that keeps failing where no ring is wanted is left: the wait grows with how long it has failed.
    internal static readonly TimeSpan Rarely = TimeSpan.FromHours(4);

    // How long a ring not up waits for what ends by itself — an Ops that does not answer, a box with no room, another
    // release's ring, another act on it — before its issue says so, and how long an update or a removal waits for a walk
    // that runs on the ring: one that hangs keeps none. The first is counted from the issue's words and the board's own
    // record of its holds, the second by each harness from when it saw that very walk.
    internal static readonly TimeSpan Long = TimeSpan.FromHours(2);

    readonly TimeProvider _time = time ?? TimeProvider.System;
    readonly ConcurrentDictionary<string, (DateTimeOffset First, DateTimeOffset Last)> _failed = new();
    readonly ConcurrentDictionary<(string Ring, int Story, string Holder), (DateTimeOffset First, DateTimeOffset Seen)> _walks = new();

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

    internal static (string Product, int Release)? Recorded(string name)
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
        foreach (var (name, d) in done.Where(d => d.Value.Run.Since is not null)) await Try(d.Release.Number, () => locks.TryAcquire(name, holder, ct));
        // Unread, no ring is removed this pass, and the others are kept.
        IReadOnlyDictionary<string, LockHolder> records = new Dictionary<string, LockHolder>();
        await Try(null, async () => records = await locks.Named(ct));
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
                await Try(d.Release.Number, async () =>
                {
                    var timed = await Timed(d, ct);
                    if (Overdue(timed)) await Locked(timed, holder, now => Wait(now, $"release #{first.Release.Number} is walked there", null, ""), ct);
                });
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

        async Task Try(int? release, Func<Task> step)
        {
            try
            {
                await step();
            }
            catch (ProviderException e) when (e.RetryAfter is null)
            {
                if (release is null) log.LogWarning("the records of the rings are left for the next pass: {Error}", e.Message);
                else log.LogWarning("the ring of release #{Release} is left for the next pass: {Error}", release, e.Message);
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

    // Slow: it is not up, and what it waits for ends by itself.
    enum Turn { Wait, Slow, Asked, Up, Make, Update, Redo, Failed, Held, Taken }

    // Where the ring stands and what its next step is, in the words of the plan.
    (Turn Turn, string Says) Next(RingDue due, RingAnswer at)
    {
        var (run, tag) = (due.Run, due.Tag);
        var up = run.Ring is { } ring && ring.Tag == tag;
        // Up by another login's word too; the address its stories are walked at is this one's to read from Ops and to say.
        var said = run.Address is { } address && address.Tag == tag && (!Own(due) || due.Ring.Allows(address.Url));
        var mine = at.Version == due.Version;
        if (at.Silent) return (up ? Turn.Wait : Turn.Slow, $"{(up ? $"{run.Ring!.Value.Url} runs `{tag}`" : $"its ring at `{tag}` waits")}{Age(run)} — {at.Reason}");
        if (at.Waits) return (Turn.Slow, $"its ring at `{tag}` waits ({at.Code}){Age(run)}: {Line(at.Reason)}");
        if (at.Code is { } code) return (Turn.Held, $"Ops refuses it ({code})");
        // One held stays the hand's until the label goes, whatever the hand did to the ring meanwhile.
        if (Own(due) && !run.Held && (at.State == RingState.Gone || at.Act == RingAct.Remove) && (run.Ring is not null || run.Asked is not null)) return (Turn.Taken, "a hand took its ring down in Ops");
        if (at is { State: RingState.Gone }) return (Turn.Make, $"its ring is asked for at `{tag}`");
        // A telemetry that stops answering for a while takes no ring down.
        if (at.Pending && up && at.Act != RingAct.Remove) return (Turn.Wait, $"{run.Ring!.Value.Url} runs `{tag}`{Age(run)}");
        var limit = TimeSpan.FromMinutes(options.Ops.Rings.Minutes);
        // What makes way for a ring made anew: how long it is waited for is counted from the word that said so.
        var removing = run.Anew ?? run.Failed?.At;
        var stuck = !run.Held && removing is { } since && _time.GetUtcNow() - due.Since(since) >= limit;
        if (at.Pending && at.Act == RingAct.Remove)
        {
            return stuck ? (Turn.Held, $"it makes way for one made anew, and its removal stands in {at.State}") : (run.Held ? Turn.Redo : removing is null ? Turn.Slow : Turn.Wait, $"{Redone}{Age(run)}");
        }
        // An act at another build takes this one once it ended; one with no records ended, and is followed at its own build alone.
        if (at.Open || at.Pending && mine)
        {
            var to = $"on its way to `{(mine ? tag : at.Version)}` ({at.Act}, {at.State})";
            if (run.Asked is not { } asked || mine && asked.Tag != tag) return (mine ? Turn.Asked : Turn.Slow, $"its ring is {to}");
            var waited = _time.GetUtcNow() - due.Since(asked.At);
            return waited < limit ? (Turn.Wait, $"its ring is {to}{Age(run)}")
                : (Turn.Held, $"it was asked for {waited.TotalMinutes:0} minutes ago and stands in {at.Act}, {at.State}");
        }
        if (at is { State: RingState.Failed, Act: RingAct.Remove }) return stuck ? (Turn.Held, "it makes way for one made anew, and its removal fails") : (Turn.Redo, Redone);
        if (Anew(due, at) && !mine) return (Turn.Redo, Redone);
        // A failure at another build is not this one's: the ring is asked to run this one.
        if (at is { State: RingState.Failed } && mine)
        {
            // Failed once and not asked for since, or a hand's that was lifted: the second try is still to be made.
            if (run.Held || run.Failed?.Tag == tag && run.Asked is null) return (Turn.Redo, $"its ring is asked for once more at `{tag}`");
            return run.Failed?.Tag == tag ? (Turn.Held, "it failed twice") : (Turn.Failed, $"its ring failed at `{tag}`");
        }
        if (!mine) return (Turn.Update, $"its ring is updated to `{tag}`");
        return said ? (Turn.Wait, $"{run.Address!.Value.Url} runs `{tag}`{Age(run)}") : (Turn.Up, $"its ring runs `{tag}`");
    }

    const string Redone = "its ring is removed, to be made anew";

    // Whether the ring takes no update to the build: it was never made, or is on its way out, or runs a version the
    // release's milestone named before.
    static bool Anew(RingDue due, RingAnswer at)
    {
        return Own(due) && (at.Act == RingAct.Remove || at is { State: RingState.Failed, Act: not RingAct.Update } || at.Version is { } runs && Of(runs) != Of(due.Version));

        static string Of(string build)
        {
            return build.Split('-')[0];
        }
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
            if (due.Run.Address is { } said && said.Tag == due.Tag && due.Ring.Allows(said.Url)) return $"{said.Url} is its ring";
        }
        else
        {
            due = await Timed(due, ct);
            var (turn, says) = Next(due, await Read(due, ct));
            // A record an older harness swept is written again.
            if (Own(due) && due.Run.Since is not null && !records.ContainsKey(NameOf(due.Product, n))) await locks.TryAcquire(NameOf(due.Product, n), holder, ct);
            if (turn == Turn.Wait || turn == Turn.Slow && !Overdue(due)) return says;
        }
        return await Locked(due, holder, now => kept is null ? Act(now, holder, ct) : Up(now, kept, ct), ct);
    }

    async Task<string> Locked(RingDue due, LockHolder holder, Func<RingDue, Task<string>> step, CancellationToken ct)
    {
        var n = due.Release.Number;
        if (!await locks.TryAcquire(n, holder, ct)) return "its ring waits for the job that holds its issue";
        try
        {
            return await Fresh(due, ct) is { } now ? await step(now) : "its ring waits: its issue changed since the board was read";
        }
        finally
        {
            await locks.Release(n, holder, ct);
        }
    }

    // The release with when its last hold came off, asked of the board only once its ring is not up for long enough to matter.
    async Task<RingDue> Timed(RingDue due, CancellationToken ct)
    {
        var run = due.Run;
        if (run.Ring is { } up && up.Tag == due.Tag || run.Moved is not { } moved || _time.GetUtcNow() - moved < TimeSpan.FromMinutes(Math.Min(options.Ops.Rings.Minutes, Long.TotalMinutes))) return due;
        return due with { Lifted = (await board.LabelEvents(due.Release.Number, Labels.Held, ct)).Where(e => !e.On).Select(e => (DateTimeOffset?)e.At).Max() };
    }

    // Whether the ring has been long on its way and its issue does not say what it waits for.
    bool Overdue(RingDue due)
    {
        return !due.Run.Waits && due.Run.Moved is { } moved && _time.GetUtcNow() - due.Since(moved) >= Long;
    }

    // Said once on the issue, with no `hand`: there is nothing for one to do.
    async Task<string> Wait(RingDue due, string why, string? reason, string says)
    {
        if (Overdue(due)) await Say(due, Texts.RingWaits, Markers.RingWaits, ("why", why), ("reason", Quoted(reason)));
        return says;
    }

    Task<string> Wait(RingDue due, RingAnswer at, string says)
    {
        return at.Silent ? Wait(due, at.Reason ?? "Ops does not answer", null, says)
            : at.Code is { } code ? Wait(due, $"Ops refuses it for now ({code})", at.Reason, says)
            : Wait(due, $"another act on it has not ended ({at.Act}, {at.State})", at.Reason, says);
    }

    // The walks of these stories that run on the ring, as what its next step waits for; null with none, or once each was
    // waited for Long. A walk is known by its lock's holder, and its time is counted anew where this harness did not look for as long.
    async Task<string?> Walked(string ring, IReadOnlySet<int> stories, CancellationToken ct)
    {
        var walks = (await locks.Holders(ct)).Where(h => stories.Contains(h.Key) && h.Value.Kind == nameof(WorkKind.Qa)).OrderBy(h => h.Key).ToList();
        var now = _time.GetUtcNow();
        Forget(ring, walks.Select(h => Key(h.Key, h.Value)).ToHashSet());
        var waited = walks.Where(h => now - _walks.AddOrUpdate(Key(h.Key, h.Value), (now, now), (_, w) => (now - w.Seen >= Long ? now : w.First, now)).First < Long).Select(h => $"#{h.Key}").ToList();
        return waited.Count == 0 ? null : string.Join(", ", waited);

        (string, int, string) Key(int story, LockHolder holder)
        {
            return (ring, story, $"{holder.Machine} {holder.Instance} {holder.Job}");
        }
    }

    void Forget(string ring, IReadOnlySet<(string, int, string)> but)
    {
        foreach (var walk in _walks.Keys.Where(w => w.Ring == ring && !but.Contains(w))) _walks.TryRemove(walk, out _);
    }

    // The release as the board says it under the lock; null where the pass's read of it is not true any more.
    async Task<RingDue?> Fresh(RingDue due, CancellationToken ct)
    {
        var n = due.Release.Number;
        if (await Open(n, ct) is not (true, { } labels) || labels.Any(Labels.Held.Contains) || !ReleaseIssues.Is(due.Release with { Labels = labels }, options.Board.ReleaseLabel)) return null;
        var run = ReleaseRun.Read(await board.Comments(n, ct), markers, await login(ct)).For(n, await board.MilestoneOf(n, ct), due.Product, options);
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
                // The label first: the word with no `hand` beside it would read as lifted, and the ring be made again.
                await board.AddLabels(n, Labels.Hand);
                await Say(due, Texts.RingTaken, $"{Markers.RingGone}\n{Markers.RingHeld}");
                log.LogWarning("release #{Release}: its ring was taken down in Ops — said, a hand's", n);
                return $"{says}, and it is made again once `hand` is lifted";
            case Turn.Slow:
                return await Wait(due, at, says);
            case Turn.Wait:
                return says;
        }

        // A walk that started on the build before this one ends there: none starts since the issue said this one.
        if (turn != Turn.Make && (turn == Turn.Update || Anew(due, at)) && due.Run.Ring is not null && await Walked(NameOf(due.Product, n), due.OnRing, ct) is { } walked)
        {
            return $"its ring waits for the walk of {walked} to go to `{due.Tag}`";
        }

        RingAnswer asked;
        if (!Own(due)) asked = await rings.UpdateTest(Key(due), due.Version, ct);
        else if (turn == Turn.Make)
        {
            _failed.TryRemove(NameOf(due.Product, n), out _);
            await locks.TryAcquire(NameOf(due.Product, n), holder, ct);
            asked = await rings.Make(Key(due), n, due.Version, due.Hotfix, ct);
        }
        else if (Anew(due, at)) return await Remake(due, turn, at, ct);
        else asked = await rings.Update(Key(due), n, due.Version, ct);

        if (asked.Silent || asked.Waits) return await Wait(due, asked, Next(due, asked).Says);
        if (asked.Code is { } refused) return await Hold(due, $"Ops refuses it ({refused})", asked.Reason);
        await Say(due, Texts.RingAsked, Markers.RingAsked(due.Tag));
        return says;
    }

    // The ring goes first, and is made on a later pass. Said before it is asked for, unless the word that it failed was
    // just said: with a ring still asked for or up on the issue, the removal would read as a person's.
    async Task<string> Remake(RingDue due, Turn turn, RingAnswer at, CancellationToken ct)
    {
        var run = due.Run;
        if (at is { State: RingState.Failed, Act: RingAct.Remove })
        {
            if (Failing(NameOf(due.Product, due.Release.Number), Again)) return Later;
            Fails(due.Product, due.Release.Number, at.Reason);
        }
        if (turn == Turn.Redo && (run.Held || run.Ring is not null || run.Asked is not null || (run.Anew ?? run.Failed?.At) is null)) await Say(due, Texts.RingAnew, Markers.RingAnew);
        var removed = await rings.Remove(Key(due), due.Release.Number, ct);
        return removed.Code is not null && !removed.Waits ? await Hold(due, $"Ops refuses to remove it ({removed.Code})", removed.Reason) : Redone;
    }

    const string Later = "its removal failed, and is asked for again later";

    // Whether the ring's removal failed too short a time ago to be asked for again: Again, and up to `most` as it keeps failing.
    bool Failing(string name, TimeSpan most)
    {
        if (!_failed.TryGetValue(name, out var failed)) return false;
        var left = failed.Last - failed.First;
        return _time.GetUtcNow() - failed.Last < (left < Again ? Again : left > most ? most : left);
    }

    void Fails(string product, int release, string? reason)
    {
        log.LogWarning("the ring of {Product}'s release #{Release} was not removed, and is asked for again: {Reason}", product, release, Line(reason));
        var now = _time.GetUtcNow();
        _failed.AddOrUpdate(NameOf(product, release), (now, now), (_, f) => (f.First, now));
    }

    async Task<string> Up(RingDue due, string? url, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(url)) return await Hold(due, "Ops says it is up and names no address", null);
        if (due.Ring.Mode == RingMode.Own && !due.Ring.Allows(url)) return await Hold(due, $"Ops says it is up at an address its product's `Ring` does not allow (https, under `{due.Ring.Domain}`)", url);
        await Say(due, Texts.RingUp, Markers.ReleaseRing(url, due.Tag), ("url", url));
        log.LogInformation("release #{Release}: its ring runs {Tag}", due.Release.Number, due.Tag);
        return $"{url} runs `{due.Tag}`";
    }

    // The label before the word: one said with no `hand` beside it reads as one a hand lifted. Where the harness stops
    // between the two, the pass after the label goes finds the same and says it.
    async Task<string> Hold(RingDue due, string why, string? reason)
    {
        await board.AddLabels(due.Release.Number, Labels.Hand);
        await Say(due, Texts.RingHeld, Markers.RingHeld, ("why", why), ("reason", Quoted(reason)));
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
        if (Failing(name, Rarely)) return Later;
        if (!await locks.TryAcquire(release, holder, ct)) return "it waits for the job that holds its issue";
        try
        {
            var run = ReleaseRun.None;
            var stories = new HashSet<int>(done?.Stories ?? new HashSet<int>());
            if (await Open(release, ct) is var (open, labels))
            {
                var said = ReleaseRun.Read(await board.Comments(release, ct), markers, await login(ct));
                stories.UnionWith(said.Shipped);
                run = said.For(release, await board.MilestoneOf(release, ct), product, options);
                if (open && labels.Contains(options.Board.ReleaseLabel ?? "") && run is { Last: not null, Published: false } && ReleaseIssues.ProductOf(labels, ReleaseIssues.Products(options)) is { } worn
                    && worn.Equals(product, StringComparison.OrdinalIgnoreCase) && options.RingOf(worn) is { Mode: RingMode.Own, Url: null })
                {
                    if (done is null || done.Tag != run.Last.Tag) return null;
                    if (labels.Any(Labels.Held.Contains)) return "it waits for what holds the release";
                }
            }
            var at = await rings.Read(product, release, ct);
            if (at is { State: not null, Open: false } and not { State: RingState.Gone })
            {
                if (run.Ring is not null && await Walked(name, stories, ct) is { } walked) return $"it waits for the walk of {walked}";
                if (at is { State: RingState.Failed, Act: RingAct.Remove })
                {
                    Fails(product, release, at.Reason);
                    // Said once where the issue can still be told: nobody reads the plan for a release that is over.
                    if (run is { LeftAt: { } left, Stays: false } && _time.GetUtcNow() - left >= Long)
                    {
                        await board.Comment(release, $"{HarnessTexts.Fill(Texts.RingStays, ("ring", Texts.ReleaseRing), ("reason", Quoted(at.Reason)))} {Texts.Signature}\n{Markers.RingStays}");
                    }
                }
                await Gone();
                at = await rings.Remove(product, release, ct);
            }
            if (at.State != RingState.Gone) return at.Silent ? at.Reason : at.Code is { } code ? $"Ops refuses its removal for now ({code})" : $"it is being removed ({at.Act}, {at.State})";
            await Gone();
            await locks.Release(name, record, ct);
            _failed.TryRemove(name, out _);
            Forget(name, new HashSet<(string, int, string)>());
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
