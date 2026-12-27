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
public sealed class OpsSettings
{
    public const string FileName = "ops-settings.json";

    // The longest reason or value a report or the log carries of a setting.
    const int MaxSaid = 300;

    readonly HarnessOptions _live;
    readonly HarnessOptions _machine;
    readonly ILogger _log;
    readonly Func<bool?> _takes;
    readonly string _path;
    readonly Lock _gate = new();

    // What the file holds: the values Ops set that were taken, or at a start what it held then.
    Dictionary<string, JsonElement> _kept = [];

    // The values of _kept in force, by path.
    Dictionary<string, JsonElement> _applied = [];
    IReadOnlyList<RefusedSetting> _refused = [];

    // The rows the last report left out.
    int _missing;

    // The last reply's settings, so the same ones again are read once.
    IReadOnlyDictionary<string, JsonElement>? _asked;

    // `options` is the machine's own, validated: it is where the values in force are written. `takes`
    // reads Ops:TakeSettings as the machine's files say it now, null when they cannot be read.
    public OpsSettings(HarnessOptions options, ILogger<OpsSettings> log, Func<bool?>? takes = null)
    {
        _live = options;
        _machine = options.Copy();
        _log = log;
        _takes = takes ?? (() => null);
        _path = Path.Combine(options.WorkRoot, FileName);
        if (string.IsNullOrWhiteSpace(options.Ops.Url)) return;
        _kept = StateFile.Read(_path, () => new Dictionary<string, JsonElement>(), log: log);
        if (options.Ops.TakeSettings) Apply(Judge(_kept));
        else if (_kept.Count > 0) _log.LogInformation("Harness:Ops:TakeSettings is off: the {Settings} setting(s) kept from Ops are not applied", _kept.Count);
    }

    // The settings in force, the same object to the end.
    public HarnessOptions Options => _live;

    // Whether the machine's own file refuses what Ops sends.
    public bool Refuses => !_live.Ops.TakeSettings;

    // Takes a reply's settings, and says whether anything in force changed. Null says nothing of them.
    public bool Take(IReadOnlyDictionary<string, JsonElement>? settings)
    {
        lock (_gate)
        {
            if (settings is null || Refuses) return false;
            if (_asked is { } asked && Same(asked, settings)) return false;
            _asked = settings;
            var changed = Apply(Judge(settings));
            Keep();
            return changed;
        }
    }

    // Reads Ops:TakeSettings again: turned off, every setting returns to the machine's and the file
    // stays; turned on, what the file holds applies again. Says whether anything in force changed.
    public bool Reread()
    {
        if (_takes() is not { } takes) return false;
        lock (_gate)
        {
            if (takes == _live.Ops.TakeSettings) return false;
            _live.Ops.TakeSettings = takes;
            _asked = null;
            if (takes) _log.LogInformation("Harness:Ops:TakeSettings is on: settings from Ops are taken");
            else _log.LogWarning("Harness:Ops:TakeSettings is off: every setting returns to the machine's own");
            return Apply(takes ? Judge(_kept) : ([], []));
        }
    }

    // The settings Ops may change with the values in force, under `budget` bytes. `takeNew` is the
    // switch as it stands, which a hand may have flipped off its setting.
    public HarnessSettings Report(bool takeNew, int budget)
    {
        lock (_gate)
        {
            if (Refuses) return new HarnessSettings { Refuses = true };
            var refused = OpsReporter.Fit(_refused, budget / 4);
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
            return new HarnessSettings { Tables = tables, Missing = missing, Refused = refused, MissingRefused = _refused.Count - refused.Count };
        }
    }

    SettingsRow Row(OpsTable table, string name, object row, bool takeNew)
    {
        var values = new List<JsonElement>();
        var ops = new List<int>();
        foreach (var (column, i) in table.Columns.Select((c, i) => (c, i)))
        {
            var value = column.Get(row) ?? (row is WorkerOptions worker ? DefaultOf(worker, column.Name) : null);
            var fromOps = _applied.ContainsKey(table.PathOf(name, column));
            if (table.Rows is null && column.Name == nameof(HarnessOptions.TakeNew) && !Equals(value, takeNew))
            {
                value = takeNew;
                fromOps = false;
            }
            values.Add(Element(value));
            if (fromOps) ops.Add(i);
        }
        return new SettingsRow(name, values, ops.Count > 0 ? ops : null);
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

    sealed record Change(string Path, OpsTable Table, string Row, OpsColumn Column, JsonElement Said, object? Value)
    {
        public void ApplyTo(HarnessOptions options)
        {
            Column.Set(Table.RowsOf(options).Single(r => r.Name == Row).Row, Value);
        }
    }

    // What of these settings applies over the machine's own, and what does not. A path refused whose
    // earlier value from Ops still stands keeps it.
    (List<Change> Taken, List<RefusedSetting> Refused) Judge(IReadOnlyDictionary<string, JsonElement> settings)
    {
        var refused = new Dictionary<string, string>(StringComparer.Ordinal);
        var asked = new List<Change>();
        foreach (var (path, value) in settings.OrderBy(s => s.Key, StringComparer.Ordinal))
        {
            if (Read(path, value, out var why) is { } change) asked.Add(change);
            else refused[path] = why;
        }
        var taken = new List<Change>();
        foreach (var (change, why) in Fitting(taken, asked)) refused[change.Path] = why;
        var earlier = refused.Keys.Where(_applied.ContainsKey).Select(p => Read(p, _applied[p], out _)).OfType<Change>().ToList();
        Fitting(taken, earlier);
        return (taken, [.. refused.Select(r => new RefusedSetting(Said(r.Key, 200), Said(r.Value, MaxSaid)))]);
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
        var applied = taken.ToDictionary(c => c.Path, c => c.Said, StringComparer.Ordinal);
        var changed = false;
        foreach (var table in OpsCatalog.Tables)
        {
            foreach (var ((name, old), (_, now)) in table.RowsOf(_live).Zip(table.RowsOf(next)).ToList())
            {
                foreach (var column in table.Columns)
                {
                    var path = table.PathOf(name, column);
                    var (was, value) = (Element(column.Get(old)), Element(column.Get(now)));
                    if (JsonElement.DeepEquals(was, value) && _applied.ContainsKey(path) == applied.ContainsKey(path)) continue;
                    changed = true;
                    _log.LogInformation("setting {Setting}: {Old} → {New} ({Owner})", path, Said(was.GetRawText(), MaxSaid), Said(value.GetRawText(), MaxSaid), applied.ContainsKey(path) ? "Ops'" : "the machine's");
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
        _applied = applied;
        return changed;
    }

    void Keep()
    {
        if (Same(_kept, _applied)) return;
        _kept = _applied;
        try
        {
            Directory.CreateDirectory(_live.WorkRoot);
            StateFile.Write(_path, _kept);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.LogWarning(e, "{Path} could not be written — this run keeps Ops' settings in memory", _path);
        }
    }

    static bool Same(IReadOnlyDictionary<string, JsonElement> a, IReadOnlyDictionary<string, JsonElement> b)
    {
        return a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var other) && JsonElement.DeepEquals(p.Value, other));
    }

    static JsonElement Element(object? value)
    {
        return JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);
    }

    static string Said(string text, int limit)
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
