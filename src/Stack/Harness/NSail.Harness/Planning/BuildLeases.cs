// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// The turns for local builds, a machine's second scarce resource after the AI's requests. A lane
// holds an agent slot for its whole voyage but a build turn only while a `dotnet` compiles (a
// run's or a watch's build, not its app), so the CPU is rationed where it is spent. When a turn frees, it goes to the WAITER OF
// HIGHEST PRIORITY (the lowest rank, the planner's order, then arrival), never to the one that asked first, except
// that a holder waiting longer than Aged goes before every one that has not, oldest first: a lane of the lowest rank
// is not starved by a steady line of gates while its seat burns its time. A holder's age runs from its first
// unanswered ask, not from this one: a seat's shell cuts a `dotnet` that waits too long, and its retry keeps the age.
// A release's suite holds its turn alone against the gates, whatever the repository's Build names: its
// browser timing bounds assume a machine no full build is starving, and a gate's clock starts at its
// turn. No gate is granted while a suite holds or awaits a turn, and a suite waits only for the turns
// gates already hold. Lanes are never held back.
// A release's job (BuildTurn.Release) takes one turn at its first build and keeps it until it ends. It goes before every
// waiter, an aged one too, so it waits once and only for builds that already run; the rest go on with the other turns.
public sealed class BuildLeases(int limit)
{
    // Shorter than a gate on a busy machine, so an aged waiter takes the next turn a gate frees.
    public static readonly TimeSpan Aged = TimeSpan.FromMinutes(15);

    sealed record Waiter(int Rank, long Seq, DateTimeOffset At, string Holder, BuildTurn Turn, TaskCompletionSource<BuildLease> Grant, int? Pid, TimeSpan Beyond);

    readonly Lock _gate = new();
    readonly List<Waiter> _waiting = [];
    readonly Dictionary<Guid, (BuildLease Lease, BuildTurn Turn, TimeSpan Beyond)> _held = [];
    // Since when each holder has asked without being granted: kept when a wait is cancelled, cleared by a grant or
    // ReleaseHolder.
    readonly Dictionary<string, DateTimeOffset> _since = [];
    // The first ask of each holder since its last grant, kept until a grant answers it, whatever the holder does
    // meanwhile: no sweep drops it, for a voyage may give up asking long before it ends.
    readonly Dictionary<string, DateTimeOffset> _unanswered = [];
    long _seq;

    // A plan change moves it: a lower limit revokes nothing (turns held run out), a higher one
    // grants the waiters at once.
    public int Limit
    {
        get { lock (_gate) return _limit; }
        set
        {
            lock (_gate)
            {
                _limit = Math.Max(1, value);
                Grant(DateTimeOffset.UtcNow);
            }
        }
    }

    int _limit = Math.Max(1, limit);

    public int Held
    {
        get { lock (_gate) return _held.Count; }
    }

    public int Waiting
    {
        get { lock (_gate) return _waiting.Count; }
    }

    // Whether this holder stands in line for a turn now.
    public bool Waits(string holder)
    {
        lock (_gate) return _waiting.Any(w => w.Holder == holder);
    }

    // Since when this holder's last ask for a turn has gone unanswered; null when it was granted, or it never asked.
    public DateTimeOffset? UnansweredSince(string holder)
    {
        lock (_gate) return _unanswered.TryGetValue(holder, out var since) ? since : null;
    }

    // A job starts with no ask of its holder's behind it: a process that outlived the last job may have left one.
    public void ForgetUnanswered(string holder)
    {
        lock (_gate) _unanswered.Remove(holder);
    }

    public IReadOnlyList<BuildLease> Holders()
    {
        lock (_gate) return _held.Values.Select(h => h.Lease).OrderBy(l => l.At).ToList();
    }

    public Task<BuildLease> Acquire(string holder, int rank, CancellationToken ct)
    {
        return Acquire(holder, rank, BuildTurn.Lane, ct);
    }

    // A lower rank is more urgent. Cancelling the wait gives up the place in line. beyond is how much
    // longer than the longest step the turn may be held (a pin's gate's browser suites, GateJob.SuitesTime).
    public async Task<BuildLease> Acquire(string holder, int rank, BuildTurn turn, CancellationToken ct, DateTimeOffset? now = null, int? pid = null, TimeSpan beyond = default)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        Waiter w;
        lock (_gate)
        {
            w = new Waiter(rank, _seq++, at, holder, turn, new TaskCompletionSource<BuildLease>(TaskCreationOptions.RunContinuationsAsynchronously), pid, beyond);
            _since.TryAdd(holder, at);
            _unanswered.TryAdd(holder, at);
            _waiting.Add(w);
            Grant(at);
        }

        await using var reg = ct.Register(() =>
        {
            lock (_gate)
            {
                if (_waiting.Remove(w))
                {
                    w.Grant.TrySetCanceled(ct);
                    Grant(DateTimeOffset.UtcNow);
                }
            }
        });
        return await w.Grant.Task;
    }

    // A lane killed mid-build never gives its turn back: no job outlasts its step's minutes (with the
    // time it asked beyond them), so a turn older than the longest one is dead and goes back to the line. A holder's age outlives its
    // waits by Aged twice over at most: one that neither waits nor holds by then died without ReleaseHolder.
    public int Sweep(TimeSpan olderThan, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        lock (_gate)
        {
            var stale = _held.Values.Where(h => at - h.Lease.At > olderThan + h.Beyond).Select(h => h.Lease.Id).ToList();
            foreach (var id in stale) _held.Remove(id);
            var gone = _since.Where(e => at - e.Value > 2 * Aged && !_waiting.Any(w => w.Holder == e.Key) && !_held.Values.Any(h => h.Lease.Holder == e.Key))
                .Select(e => e.Key).ToList();
            foreach (var holder in gone) _since.Remove(holder);
            if (stale.Count > 0) Grant(at);
            return stale.Count;
        }
    }

    // A turn whose process is gone (a lane's build killed by its tool's timeout, which no trap
    // outlives) goes back to the line at once, not when it ages out.
    public int SweepDead(Func<int, bool> alive, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            var dead = _held.Values.Where(h => h.Lease.Pid is { } pid && !alive(pid)).Select(h => h.Lease.Id).ToList();
            foreach (var id in dead) _held.Remove(id);
            if (dead.Count > 0) Grant(now ?? DateTimeOffset.UtcNow);
            return dead.Count;
        }
    }

    public int ReleaseHolder(string holder, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            _since.Remove(holder);
            _unanswered.Remove(holder);
            var gone = _held.Values.Where(h => h.Lease.Holder == holder).Select(h => h.Lease.Id).ToList();
            foreach (var id in gone) _held.Remove(id);
            if (gone.Count > 0) Grant(now ?? DateTimeOffset.UtcNow);
            return gone.Count;
        }
    }

    public bool Release(Guid id, DateTimeOffset? now = null)
    {
        lock (_gate)
        {
            var had = _held.Remove(id);
            Grant(now ?? DateTimeOffset.UtcNow);
            return had;
        }
    }

    // Aging orders who is next; Grantable still decides what may be granted beside what.
    void Grant(DateTimeOffset at)
    {
        while (_held.Count < _limit)
        {
            var next = _waiting.OrderBy(x => Order(x, at)).FirstOrDefault(Grantable);
            if (next is null) return;
            _waiting.Remove(next);
            _since.Remove(next.Holder);
            // A holder that asked twice at once still waits for the turn this grant did not give.
            var left = _waiting.Where(w => w.Holder == next.Holder).ToList();
            if (left.Count > 0) _unanswered[next.Holder] = left.Min(w => w.At);
            else _unanswered.Remove(next.Holder);
            var lease = new BuildLease(Guid.NewGuid(), next.Holder, at, next.Pid);
            _held[lease.Id] = (lease, next.Turn, next.Beyond);
            next.Grant.TrySetResult(lease);
        }
    }

    (int Tier, long Key, long Seq) Order(Waiter w, DateTimeOffset at)
    {
        if (w.Turn == BuildTurn.Release) return (0, w.Rank, w.Seq);
        var since = _since.GetValueOrDefault(w.Holder, w.At);
        return at - since > Aged ? (1, since.UtcTicks, w.Seq) : (2, w.Rank, w.Seq);
    }

    bool Grantable(Waiter w)
    {
        return w.Turn switch
        {
            BuildTurn.Gate => !_held.Values.Any(h => IsSuite(h.Turn)) && !_waiting.Any(x => IsSuite(x.Turn)),
            BuildTurn.Suite or BuildTurn.Release => !_held.Values.Any(h => h.Turn == BuildTurn.Gate),
            _ => true,
        };
    }

    static bool IsSuite(BuildTurn turn)
    {
        return turn is BuildTurn.Suite or BuildTurn.Release;
    }
}

// What a build turn is for: a suite is held alone against the gates, and a release's job goes before every waiter too
// (BuildLeases).
public enum BuildTurn
{
    Lane,
    Gate,
    Suite,
    Release,
}
