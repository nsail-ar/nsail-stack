// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Json;
using NSail.Harness.Api;
using NSail.Harness.Jobs;
using NSail.Harness.Lanes;
using NSail.Harness.Workers;

namespace NSail.Harness;

// The settings Ops holds over the machine's files (HarnessReply.Settings), kept in ops-settings.json
// under WorkRoot and written into the one HarnessOptions every part reads. They are no configuration
// source: a source merges a list by index, and what the file holds is judged like a reply, since
// anything that runs as this user can write there. Each setting is judged alone: one refused keeps the
// value in force, the rest apply. With no Ops:Url, or with Ops:TakeSettings off, nothing of it applies.
//
// A hand at the machine sets one too (Set), judged by the same code and kept in hand-settings.json. Between
// a hand and Ops the later act holds, and one of Ops' never costs a hand's other settings their place.
// TakeNew is the loop's switch (HarnessLoop.SetTakeNew): no hand's value of it is kept here.
public sealed class OpsSettings
{
    public const string FileName = "ops-settings.json";

    public const string HandsFileName = "hand-settings.json";

    const string LaterHolds = "a later change at the machine holds";

    // In ops-settings.json beside the settings: the Ops that set them. No setting's path reads so.
    const string SetBy = "$ops";

    // The longest reason or value a report or the log carries of a setting.
    const int MaxSaid = 300;

    readonly HarnessOptions _live;
    readonly HarnessOptions _machine;
    readonly ILogger _log;
    readonly Func<bool?> _takes;
    readonly string _path;
    readonly string _handsPath;
    readonly Lock _gate = new();

    // What the file holds: the values Ops set that were taken, or at a start what it held then.
    Dictionary<string, JsonElement> _kept = [];

    // What a hand set, by path: one that cannot stand now is held for when it can.
    readonly Dictionary<string, HandSetting> _hands = new(StringComparer.Ordinal);

    // What Ops last sent, by path, taken or not.
    IReadOnlyDictionary<string, JsonElement> _sent = new Dictionary<string, JsonElement>();
    string _handsWritten = "";

    // Every value over the machine's in force, a hand's and Ops'; whose each is; and the hands' that cannot stand.
    List<Change> _inForce = [];
    Dictionary<string, string> _owners = [];
    HashSet<string> _idle = [];

    // Ops' values in force, by path.
    Dictionary<string, JsonElement> _applied = [];
    IReadOnlyList<RefusedSetting> _refused = [];

    // The rows the last report left out.
    int _missing;

    // The last reply's settings, so the same ones again are read once.
    IReadOnlyDictionary<string, JsonElement>? _asked;
    IReadOnlyDictionary<string, DateTimeOffset>? _askedAt;

    // `options` is the machine's own, validated: it is where the values in force are written. `takes`
    // reads Ops:TakeSettings as the machine's files say it now, null when they cannot be read.
    public OpsSettings(HarnessOptions options, ILogger<OpsSettings> log, Func<bool?>? takes = null)
    {
        _live = options;
        _machine = options.Copy();
        _log = log;
        _takes = takes ?? (() => null);
        _path = Path.Combine(options.WorkRoot, FileName);
        _handsPath = Path.Combine(options.WorkRoot, HandsFileName);
        var sent = ReadHands();
        var ops = Address(options.Ops.Url);
        var reports = ops is not null;
        if (ops is not null) ReadKept(ops);
        foreach (var (path, value) in _kept) sent.TryAdd(path, value);
        _sent = sent;
        Apply(reports && options.Ops.TakeSettings ? JudgeKept() : Judge(None, [], []));
        if (reports && !options.Ops.TakeSettings && _kept.Count > 0) _log.LogInformation("Harness:Ops:TakeSettings is off: the {Settings} setting(s) kept from Ops are not applied", _kept.Count);
    }

    // An Ops' address as two spellings of one compare: no blank edge, no trailing slash, the host in
    // lower case. Null for none.
    internal static string? Address(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var trimmed = url.Trim().TrimEnd('/');
        return Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ? $"{uri.Scheme}://{uri.Authority.ToLowerInvariant()}{uri.AbsolutePath.TrimEnd('/')}" : trimmed;
    }

    // Reads what the file keeps, for the Ops this Harness reports to. What another Ops set is dropped:
    // this one holds nothing of it and would never let it go. A file that names no Ops is this one's,
    // and names it from here on.
    void ReadKept(string ops)
    {
        var file = StateFile.Read(_path, () => new Dictionary<string, JsonElement>(), log: _log);
        var by = file.Remove(SetBy, out var named) && named.ValueKind == JsonValueKind.String ? Address(named.GetString()) : null;
        if (by is null || by == ops)
        {
            _kept = file;
            if (by is null && file.Count > 0) WriteKept();
            return;
        }
        if (file.Count > 0) _log.LogWarning("{Path} keeps {Settings} setting(s) the Ops at {Was} set, and this Harness reports to {Now}: they are dropped", _path, file.Count, by, ops);
        WriteKept();
    }

    // The settings in force, the same object to the end.
    public HarnessOptions Options => _live;

    // Whether the machine's own file refuses what Ops sends.
    public bool Refuses => !_live.Ops.TakeSettings;

    // Takes a reply's settings with when each was set, and says whether anything in force changed, or when
    // TakeNew was set. Null says nothing of them.
    public bool Take(IReadOnlyDictionary<string, JsonElement>? settings, IReadOnlyDictionary<string, DateTimeOffset>? at = null)
    {
        lock (_gate)
        {
            if (settings is null || Refuses) return false;
            if (_asked is { } asked && Same(asked, settings) && Same(_askedAt, at)) return false;
            (_asked, _askedAt) = (settings, at);
            var later = Later(settings, at);
            _sent = settings;
            var judged = Judge(settings, _inForce, later);
            foreach (var path in later.Where(p => !judged.Taken.Any(t => t.ByHand && t.Path == p))) _hands.Remove(path);
            var changed = Apply(judged);
            const string takeNew = nameof(HarnessOptions.TakeNew);
            if (judged.Refused.All(r => r.Path != takeNew))
            {
                var set = at?.TryGetValue(takeNew, out var when) == true ? when : (DateTimeOffset?)null;
                changed |= set != _live.TakeNewSetAt;
                _live.TakeNewSetAt = set;
            }
            Keep();
            KeepHands();
            return changed;
        }
    }

    // The settings a hand holds that Ops set, or returned to the machine's, after it: by the time Ops says,
    // or with none by a value it was not sending before.
    HashSet<string> Later(IReadOnlyDictionary<string, JsonElement> settings, IReadOnlyDictionary<string, DateTimeOffset>? at)
    {
        var later = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, hand) in _hands.ToList())
        {
            var sends = settings.TryGetValue(path, out var value);
            var yields = at?.TryGetValue(path, out var set) == true ? set > hand.At
                : sends && (!_sent.TryGetValue(path, out var before) || !JsonElement.DeepEquals(before, value) || hand.Yields);
            _hands[path] = hand with { Yields = yields };
            if (yields) later.Add(path);
        }
        return later;
    }

    // Sets one setting for a hand, over whatever holds it, and returns the value in force; throws
    // SettingRefused with the reason, and nothing changed, for one that cannot stand beside those in force.
    internal JsonElement Set(string path, JsonElement value, string by, DateTimeOffset at)
    {
        lock (_gate)
        {
            var change = Read(path, value, out var why) ?? throw new SettingRefused(Said(why, MaxSaid));
            var others = _inForce.Where(c => c.Path != path).ToList();
            if (Problem([.. others, change]) is { } problem) throw new SettingRefused(Said(problem, MaxSaid));
            var machine = change.Table.RowsOf(_machine).Single(r => r.Name == change.Row).Row;
            var file = JsonElement.DeepEquals(Element(change.Column.Get(machine)), Element(change.Value));
            _hands[path] = new HandSetting(value.Clone(), at, by, file);
            var refused = _refused.Where(r => r.Path != path).ToList();
            if (!Refuses && _sent.ContainsKey(path)) refused.Add(new RefusedSetting(Said(path, 200), LaterHolds));
            // The same value by the same hand again changes nothing in force, and is an act the log says.
            if (!Apply((file ? others : [.. others, change with { ByHand = true }], refused)))
            {
                var same = Said(Element(change.Value).GetRawText(), MaxSaid);
                _log.LogInformation("setting {Setting}: {Old} → {New} ({Owner})", path, same, same, by);
            }
            // The next reply is judged again: one Ops sent may stand beside this one now.
            _asked = null;
            if (!Refuses && !string.IsNullOrWhiteSpace(_live.Ops.Url)) Keep();
            KeepHands();
            return Element(InForce(change.Table.RowsOf(_live).Single(r => r.Name == change.Row).Row, change.Column));
        }
    }

    // What a hand asks TakeNew to be; throws SettingRefused as Set does.
    internal bool ReadTakeNew(JsonElement value)
    {
        return (bool)(Read(nameof(HarnessOptions.TakeNew), value, out var why) ?? throw new SettingRefused(why)).Value!;
    }

    // Reads Ops:TakeSettings again: turned off, every setting of Ops' returns to the machine's and the
    // file stays; turned on, what the file holds applies again. Says whether anything in force changed.
    public bool Reread()
    {
        if (_takes() is not { } takes) return false;
        lock (_gate)
        {
            if (takes == _live.Ops.TakeSettings) return false;
            _live.Ops.TakeSettings = takes;
            _asked = null;
            if (takes) _log.LogInformation("Harness:Ops:TakeSettings is on: settings from Ops are taken");
            else _log.LogWarning("Harness:Ops:TakeSettings is off: every setting of Ops' returns to the machine's own");
            return Apply(takes ? JudgeKept() : Judge(None, [], []));
        }
    }

    // The settings Ops may change with the values in force, under `budget` bytes. `takeNew` is the
    // switch as it stands, and whether a hand's act holds it.
    public HarnessSettings Report((bool Value, bool ByHand) takeNew, int budget)
    {
        lock (_gate)
        {
            if (Refuses) return new HarnessSettings { Refuses = true };
            const string flag = nameof(HarnessOptions.TakeNew);
            IReadOnlyList<RefusedSetting> all = takeNew.ByHand && _applied.ContainsKey(flag) && _refused.All(r => r.Path != flag) ? [.. _refused, new(flag, LaterHolds)] : _refused;
            var refused = OpsReporter.Fit(all, budget / 4);
            var room = budget - refused.Sum(OpsReporter.Cost);
            var missing = 0;
            var tables = new List<SettingsTable>();
            foreach (var table in OpsCatalog.Tables)
            {
                var rows = table.RowsOf(_live).Select(r => Row(table, r.Name, r.Row, takeNew)).ToList();
                var head = new SettingsTable(table.Of, [.. table.Columns.Select(OpsCatalog.Wire)], []);
                var cost = OpsReporter.Cost(head);
                if (cost > room)
                {
                    missing += rows.Count;
                    continue;
                }
                room -= cost;
                var fit = OpsReporter.Fit(rows, room);
                room -= fit.Sum(OpsReporter.Cost);
                missing += rows.Count - fit.Count;
                tables.Add(head with { Rows = fit });
            }
            if (missing > 0 && missing != _missing) _log.LogWarning("{Missing} rows of settings do not fit the report to Ops: Harness:Ops:MaxBytes is short for this machine's workers", missing);
            _missing = missing;
            return new HarnessSettings { Tables = tables, Missing = missing, Refused = refused, MissingRefused = all.Count - refused.Count };
        }
    }

    SettingsRow Row(OpsTable table, string name, object row, (bool Value, bool ByHand) takeNew)
    {
        var values = new List<JsonElement>();
        var ops = new List<int>();
        foreach (var (column, i) in table.Columns.Select((c, i) => (c, i)))
        {
            var value = InForce(row, column);
            var fromOps = _applied.ContainsKey(table.PathOf(name, column));
            if (table.Rows is null && column.Name == nameof(HarnessOptions.TakeNew) && takeNew.ByHand)
            {
                value = takeNew.Value;
                fromOps = false;
            }
            values.Add(Element(value));
            if (fromOps) ops.Add(i);
        }
        return new SettingsRow(name, values, ops.Count > 0 ? ops : null);
    }

    static object? InForce(object row, OpsColumn column)
    {
        return column.Get(row) ?? (row is WorkerOptions worker ? DefaultOf(worker, column.Name) : null);
    }

    // What a worker that sets none runs with.
    static object? DefaultOf(WorkerOptions worker, string column)
    {
        if (column == nameof(WorkerOptions.Minutes)) return WorkerTypes.All.TryGetValue(worker.Type, out var type) ? type.Minutes : null;
        if (!string.Equals(worker.Type, "Watch", StringComparison.OrdinalIgnoreCase)) return null;
        return column switch
        {
            nameof(WorkerOptions.Every) => WatchJob.DefaultEvery,
            nameof(WorkerOptions.Lookback) => WatchJob.DefaultLookback,
            nameof(WorkerOptions.MaxStories) => WatchJob.DefaultMaxStories,
            nameof(WorkerOptions.IngestLag) => WatchJob.DefaultIngestLag,
            _ => null,
        };
    }

    sealed record Change(string Path, OpsTable Table, string Row, OpsColumn Column, JsonElement Said, object? Value, bool ByHand = false)
    {
        public void ApplyTo(HarnessOptions options)
        {
            Column.Set(Table.RowsOf(options).Single(r => r.Name == Row).Row, Value);
        }
    }

    // What a hand set and when. File: it is the machine's own value, so the file goes on deciding it and
    // only Ops' older one is held off. Yields: Ops' last word on it is later, and was refused.
    sealed record HandSetting(JsonElement Value, DateTimeOffset At, string By, bool File = false, bool Yields = false);

    // hand-settings.json: the hands' settings, and for each what Ops was sending.
    sealed record HandsFile(Dictionary<string, HandSetting?>? Set, Dictionary<string, JsonElement>? Sent);

    static readonly Dictionary<string, JsonElement> None = [];

    // What the file holds is older than any hand's.
    (List<Change> Taken, List<RefusedSetting> Refused) JudgeKept()
    {
        return Judge(_kept, [.. _kept.Select(k => Read(k.Key, k.Value, out _)).OfType<Change>()], []);
    }

    // What of these settings of Ops', and of the hands', applies over the machine's own, and what of Ops'
    // does not. `before` is what stood until now: a path refused whose earlier value from Ops still stands
    // keeps it, and a hand's setting keeps the ones it cannot stand without. `later` are the hands' that Ops
    // changed after them; it returns without those whose value from Ops was refused, which stay the hand's.
    (List<Change> Taken, List<RefusedSetting> Refused) Judge(IReadOnlyDictionary<string, JsonElement> settings, IReadOnlyList<Change> before, HashSet<string> later)
    {
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var asked = new List<Change>();
        foreach (var (path, value) in settings.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            if (Read(path, value, out var why) is { } change) asked.Add(change);
            else refused[path] = why;
        }
        later.ExceptWith(refused.Keys);
        var hands = _hands.Where(h => !h.Value.File).Select(h => Read(h.Key, h.Value.Value, out _)).OfType<Change>().Select(c => c with { ByHand = true }).ToList();
        List<Change> taken;
        List<(Change Change, string Why)> left;
        HashSet<string> standing;
        while (true)
        {
            var held = _hands.Keys.Where(p => !later.Contains(p)).ToHashSet(StringComparer.Ordinal);
            taken = Standing([.. hands.Where(h => held.Contains(h.Path))], [.. before.Where(b => !held.Contains(b.Path))]);
            standing = [.. held.Where(p => _hands[p].File || Holds(taken, p))];
            var needed = taken.Where(t => !held.Contains(t.Path)).Select(t => t.Path).ToHashSet(StringComparer.Ordinal);
            var open = asked.Where(c => !standing.Contains(c.Path)).ToList();
            left = Fitting(taken, [.. open.Where(c => !needed.Contains(c.Path))]);
            foreach (var change in open.Where(c => needed.Contains(c.Path)))
            {
                List<Change> with = [.. taken.Where(t => t.Path != change.Path), change];
                if (Problem(with) is { } why) left.Add((change, why));
                else taken = with;
            }
            var lost = left.Where(l => later.Contains(l.Change.Path)).ToList();
            if (lost.Count == 0)
            {
                foreach (var path in needed.Where(p => !settings.ContainsKey(p))) refused[path] = "a change at the machine needs the value in force";
                break;
            }
            foreach (var (change, why) in lost)
            {
                refused[change.Path] = why;
                later.Remove(change.Path);
            }
        }
        foreach (var (change, why) in left) refused[change.Path] = why;
        foreach (var change in asked.Where(c => standing.Contains(c.Path))) refused.TryAdd(change.Path, LaterHolds);
        Fitting(taken, [.. before.Where(b => !b.ByHand && refused.ContainsKey(b.Path) && !standing.Contains(b.Path) && !Holds(taken, b.Path))]);
        Fitting(taken, [.. hands.Where(h => !later.Contains(h.Path) && !Holds(taken, h.Path))]);
        return (taken, [.. refused.Select(r => new RefusedSetting(Said(r.Key, 200), Said(r.Value, MaxSaid)))]);
    }

    static bool Holds(List<Change> taken, string path)
    {
        return taken.Any(t => t.Path == path);
    }

    // The hands' settings that stand, each beside no more of `before` than it needs: a worker a hand turned
    // on may stand on the schedule Ops sent.
    List<Change> Standing(List<Change> hands, IReadOnlyList<Change> before)
    {
        var taken = new List<Change>();
        var left = Fitting(taken, hands).Select(l => l.Change).ToList();
        foreach (var group in left.Select(l => new List<Change> { l }).Prepend(left))
        {
            var more = group.Where(c => !Holds(taken, c.Path)).ToList();
            var needs = before.Where(b => !Holds(taken, b.Path)).ToList();
            if (more.Count == 0 || Problem([.. taken, .. needs, .. more]) is not null) continue;
            foreach (var one in needs.ToList())
            {
                if (Problem([.. taken, .. needs.Where(n => n != one), .. more]) is null) needs.Remove(one);
            }
            taken.AddRange([.. needs, .. more]);
        }
        return taken;
    }

    Change? Read(string path, JsonElement value, out string why)
    {
        why = "";
        try
        {
            var (table, row, column) = OpsCatalog.Find(_machine, path);
            var parsed = OpsCatalog.Parse(column, value);
            OpsCatalog.Check(_machine, column, parsed);
            return new Change(path, table, row, column, value, parsed);
        }
        catch (SettingRefused e)
        {
            why = e.Message;
            return null;
        }
    }

    // Moves into `taken` every change the Harness's own validation admits beside the ones there, and
    // returns the others with its word on each. One refused is tried again once another was taken: a
    // worker turned on may need the schedule sent beside it.
    List<(Change Change, string Why)> Fitting(List<Change> taken, List<Change> changes)
    {
        while (true)
        {
            var left = new List<(Change, string)>();
            var before = taken.Count;
            Split(taken, changes, left);
            if (left.Count == 0 || taken.Count == before) return left;
            changes = [.. left.Select(l => l.Item1)];
        }
    }

    void Split(List<Change> taken, IReadOnlyList<Change> changes, List<(Change, string)> left)
    {
        if (changes.Count == 0) return;
        if (Problem([.. taken, .. changes]) is not { } why)
        {
            taken.AddRange(changes);
            return;
        }
        if (changes.Count == 1)
        {
            left.Add((changes[0], why));
            return;
        }
        var half = changes.Count / 2;
        Split(taken, [.. changes.Take(half)], left);
        Split(taken, [.. changes.Skip(half)], left);
    }

    string? Problem(IReadOnlyList<Change> changes)
    {
        try
        {
            With(changes).Validate();
            return null;
        }
        catch (InvalidOperationException e)
        {
            return e.Message;
        }
    }

    HarnessOptions With(IReadOnlyList<Change> changes)
    {
        var options = _machine.Copy();
        foreach (var change in changes) change.ApplyTo(options);
        return options;
    }

    // Writes the values into the options every part reads, each part's reference replaced whole: a reader
    // midway holds what it took. Says in the log every setting whose value or owner changed.
    bool Apply((List<Change> Taken, List<RefusedSetting> Refused) judged)
    {
        var (taken, refused) = judged;
        foreach (var r in refused.Except(_refused)) _log.LogWarning("setting {Setting} from Ops is not applied: {Why}", r.Path, r.Why);
        _refused = refused;
        var next = With(taken);
        var applied = taken.Where(c => !c.ByHand).ToDictionary(c => c.Path, c => c.Said, StringComparer.Ordinal);
        var owners = taken.ToDictionary(c => c.Path, c => c.ByHand ? _hands[c.Path].By : "Ops'", StringComparer.Ordinal);
        foreach (var (path, hand) in _hands.Where(h => h.Value.File)) owners.TryAdd(path, hand.By);
        var changed = false;
        foreach (var table in OpsCatalog.Tables)
        {
            foreach (var ((name, old), (_, now)) in table.RowsOf(_live).Zip(table.RowsOf(next)).ToList())
            {
                foreach (var column in table.Columns)
                {
                    var path = table.PathOf(name, column);
                    var (was, value) = (Element(column.Get(old)), Element(column.Get(now)));
                    if (JsonElement.DeepEquals(was, value) && _owners.GetValueOrDefault(path) == owners.GetValueOrDefault(path)) continue;
                    changed = true;
                    _log.LogInformation("setting {Setting}: {Old} → {New} ({Owner})", path, Said(was.GetRawText(), MaxSaid), Said(value.GetRawText(), MaxSaid), owners.GetValueOrDefault(path) ?? "the machine's");
                }
            }
        }
        if (changed)
        {
            foreach (var property in OpsCatalog.Bound(typeof(HarnessOptions)).Where(p => !p.IsDefined(typeof(MachineOwnAttribute), false)))
            {
                property.SetValue(_live, property.GetValue(next));
            }
            _live.TakeNewFromOps = applied.ContainsKey(nameof(HarnessOptions.TakeNew)) ? next.TakeNew : null;
        }
        (_applied, _owners, _inForce) = (applied, owners, taken);
        var idle = _hands.Keys.Where(p => !owners.ContainsKey(p) || applied.ContainsKey(p)).ToHashSet(StringComparer.Ordinal);
        foreach (var path in idle.Except(_idle))
        {
            var why = Read(path, _hands[path].Value, out var unread) is { } change ? Problem([.. taken.Where(t => t.Path != path), change]) : unread;
            _log.LogWarning("setting {Setting} from {Owner} is not applied: {Why}", Said(path, 200), _hands[path].By, Said(why ?? "", MaxSaid));
        }
        _idle = idle;
        return changed;
    }

    void Keep()
    {
        if (Same(_kept, _applied)) return;
        _kept = _applied;
        WriteKept();
    }

    void WriteKept()
    {
        try
        {
            Directory.CreateDirectory(_live.WorkRoot);
            StateFile.Write(_path, _kept.Count > 0 && Address(_live.Ops.Url) is { } ops ? new Dictionary<string, JsonElement>(_kept) { [SetBy] = Element(ops) } : _kept);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(e, "{Path} could not be written — this run keeps Ops' settings in memory", _path);
        }
    }

    // Reads the hands' settings, and returns what Ops was sending for each.
    Dictionary<string, JsonElement> ReadHands()
    {
        var file = StateFile.Read(_handsPath, () => new HandsFile(null, null), log: _log);
        foreach (var (path, hand) in file.Set ?? [])
        {
            if (hand is null || hand.Value.ValueKind == JsonValueKind.Undefined || path == nameof(HarnessOptions.TakeNew)) continue;
            _hands[path] = hand with { By = string.IsNullOrWhiteSpace(hand.By) ? "a hand" : Said(hand.By, 100) };
        }
        return new Dictionary<string, JsonElement>(file.Sent ?? [], StringComparer.Ordinal);
    }

    void KeepHands()
    {
        var file = new HandsFile(_hands.ToDictionary(h => h.Key, h => (HandSetting?)h.Value), _sent.Where(s => _hands.ContainsKey(s.Key)).ToDictionary());
        var text = JsonSerializer.Serialize(file);
        if (text == _handsWritten || _hands.Count == 0 && !File.Exists(_handsPath)) return;
        _handsWritten = text;
        try
        {
            Directory.CreateDirectory(_live.WorkRoot);
            StateFile.Write(_handsPath, file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(e, "{Path} could not be written — this run keeps the hands' settings in memory", _handsPath);
        }
    }

    static bool Same(IReadOnlyDictionary<string, DateTimeOffset>? a, IReadOnlyDictionary<string, DateTimeOffset>? b)
    {
        return (a?.Count ?? 0) == (b?.Count ?? 0) && (a is null || a.All(p => b!.TryGetValue(p.Key, out var other) && p.Value == other));
    }

    static bool Same(IReadOnlyDictionary<string, JsonElement> a, IReadOnlyDictionary<string, JsonElement> b)
    {
        return a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var other) && JsonElement.DeepEquals(p.Value, other));
    }

    internal static JsonElement Element(object? value)
    {
        return JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
    }

    internal static string Said(string text, int limit)
    {
        return OpsReporter.Cut(new string([.. text.Select(c => char.IsControl(c) ? ' ' : c)]), limit)!;
    }

    // Ops:TakeSettings as the machine's configuration says it now: the last source that names it, a file
    // read again from the disk. True when none does, null when a file cannot be read or what it says is no
    // answer, which leaves the last word standing.
    internal static bool? TakesNow(IConfiguration configuration)
    {
        const string key = $"{HarnessOptions.Section}:{nameof(HarnessOptions.Ops)}:{nameof(OpsOptions.TakeSettings)}";
        if (configuration is not IConfigurationRoot root) return null;
        foreach (var provider in root.Providers.Reverse())
        {
            var now = provider;
            if (provider is JsonConfigurationProvider file)
            {
                now = new JsonConfigurationProvider(new JsonConfigurationSource { Path = file.Source.Path, FileProvider = file.Source.FileProvider, Optional = true });
                try
                {
                    now.Load();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or FormatException)
                {
                    return null;
                }
            }
            if (now.TryGet(key, out var said) && said is not null) return bool.TryParse(said, out var takes) ? takes : null;
        }
        return true;
    }
}
