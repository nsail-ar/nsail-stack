// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Lanes;

// What a hand, Ops or the provider set on this machine and a restart must not forget (state.json): the
// pause and whether Ops made it, the take-new switch, the quota wall, the last act of Ops applied (so a
// restart applies none again) and the stories a worker's ending left settled (HarnessLoop.Settled). A
// wall already past is dropped on read.
public sealed class HarnessState
{
    readonly string? _path;
    readonly ILogger? _log;
    readonly Lock _gate = new();
    StateData _data;

    // No root keeps it in memory only.
    public HarnessState(string? root, ILogger? log = null)
    {
        _log = log;
        if (root is null)
        {
            _data = new StateData();
            return;
        }
        Directory.CreateDirectory(root);
        _path = Path.Combine(root, "state.json");
        _data = StateFile.Read(_path, () => new StateData(), log: log);
        if (_data.QuotaUntil is { } q && q <= DateTimeOffset.UtcNow) _data.QuotaUntil = null;
    }

    public string? Paused => _data.Paused;

    public DateTimeOffset? PausedSince => _data.PausedSince;

    public DateTimeOffset? QuotaUntil => _data.QuotaUntil;

    public bool? TakeNew => _data.TakeNew;

    public bool PausedByOps => _data.PausedByOps;

    // The Id of the last pause or resume of Ops this machine applied.
    public string? OpsAct => _data.OpsAct;

    // By `worker#story`: when the worker's ending left the story where the worker takes it.
    public IReadOnlyDictionary<string, DateTimeOffset> Settled => _data.Settled;

    public void Set(string? paused, DateTimeOffset? pausedSince, DateTimeOffset? quotaUntil, bool? takeNew, bool pausedByOps = false)
    {
        lock (_gate)
        {
            _data = new StateData { Paused = paused, PausedSince = pausedSince, QuotaUntil = quotaUntil, TakeNew = takeNew, PausedByOps = paused is not null && pausedByOps, OpsAct = _data.OpsAct, Settled = _data.Settled };
            Write();
        }
    }

    public void Acted(string id)
    {
        lock (_gate)
        {
            _data.OpsAct = id;
            Write();
        }
    }

    public void Settle(IReadOnlyDictionary<string, DateTimeOffset> settled)
    {
        lock (_gate)
        {
            _data.Settled = new Dictionary<string, DateTimeOffset>(settled);
            Write();
        }
    }

    // Under _gate.
    void Write()
    {
        if (_path is null) return;
        try
        {
            StateFile.Write(_path, _data);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log?.LogWarning(e, "state file {Path} could not be written — this run keeps it in memory", _path);
        }
    }

    sealed class StateData
    {
        public string? Paused { get; set; }
        public DateTimeOffset? PausedSince { get; set; }
        public DateTimeOffset? QuotaUntil { get; set; }
        public bool? TakeNew { get; set; }
        public bool PausedByOps { get; set; }
        public string? OpsAct { get; set; }
        public Dictionary<string, DateTimeOffset> Settled { get; set; } = [];
    }
}
