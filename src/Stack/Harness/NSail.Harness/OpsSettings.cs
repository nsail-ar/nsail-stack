// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NSail.Harness.Api;
using NSail.Harness.Lanes;
using NSail.Harness.Workers;

namespace NSail.Harness;

// The settings Ops holds for this machine (OptionClasses.Ops), laid over the machine's own in the live
// HarnessOptions: what runs reads them from there, so a change reaches the next pass with no restart
// and cuts nothing that runs. Each reply carries Ops' whole set: a setting it no longer names returns
// to the machine's value. Each change is judged alone (a setting the machine owns or does not define,
// a value its type, bounds or the workers' own check refuses is named in the next report), and what is
// taken is kept in `ops-settings.json` under WorkRoot, laid over the machine's files at every start.
// Harness:Ops:TakeSettings false on the machine refuses them all, the kept ones included.
public sealed class OpsSettings
{
    public const string FileName = "ops-settings.json";

    readonly HarnessOptions _live;
    readonly Func<bool> _takes;
    readonly string? _path;
    readonly ILogger? _log;
    readonly Lock _gate = new();
    readonly IReadOnlyList<Setting> _catalogue;
    readonly Dictionary<string, Setting> _byPath;
    // Each setting's value on the machine's own files, as it stood at the start.
    readonly Dictionary<string, string> _machine;
    Dictionary<string, JsonElement> _taken = new(StringComparer.OrdinalIgnoreCase);
    IReadOnlyList<RefusedSetting> _refused = [];
    bool _refusing;

    // The paths a change moved, raised once the live options hold them.
    public event Action<IReadOnlyCollection<string>>? Changed;

    // No root keeps what is taken in memory only; takes reads the machine's switch each time.
    public OpsSettings(HarnessOptions live, string? root, Func<bool>? takes = null, ILogger? log = null)
    {
        _live = live;
        _takes = takes ?? (() => live.Ops.TakeSettings);
        _log = log;
        _catalogue = Catalogue(live);
        _byPath = _catalogue.ToDictionary(s => s.Path, StringComparer.OrdinalIgnoreCase);
        _machine = _catalogue.ToDictionary(s => s.Path, s => Text(s.Get(live), s.Clr), StringComparer.OrdinalIgnoreCase);
        if (root is not null)
        {
            Directory.CreateDirectory(root);
            _path = Path.Combine(root, FileName);
        }
        _refusing = !_takes();
        if (_refusing) return;
        var kept = _path is null ? new KeptData() : StateFile.Read(_path, () => new KeptData(), log: log);
        if (kept.Settings.Count > 0) Take(kept.Settings);
    }

    // Moves by one with every change applied: a pass that saw another fits itself again.
    public int Version => Volatile.Read(ref _version);

    int _version;

    public bool Taken
    {
        get { lock (_gate) return !_refusing; }
    }

    // The value Ops set for a path, or null where it is the machine's.
    public JsonElement? OpsValue(string path)
    {
        lock (_gate) return _taken.TryGetValue(path, out var v) ? v : null;
    }

    // A reply's settings: the whole set Ops holds for this machine. Null says nothing and changes nothing.
    public void Take(IReadOnlyDictionary<string, JsonElement>? settings)
    {
        if (settings is null) return;
        IReadOnlyCollection<string> moved;
        lock (_gate)
        {
            if (_refusing) return;
            var (taken, refused) = Judge(settings);
            foreach (var r in refused.Where(r => !_refused.Contains(r)))
            {
                _log?.LogWarning("setting {Path} from Ops refused: {Why}", r.Path, r.Why);
            }
            _refused = refused;
            moved = Apply(taken);
            Keep();
        }
        if (moved.Count > 0) Changed?.Invoke(moved);
    }

    // Read at every report: the machine's switch turned off returns every setting to the machine's
    // value and keeps the file for when it is turned on again.
    public void Refresh()
    {
        bool takes;
        try
        {
            takes = _takes();
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException)
        {
            takes = false;
        }
        IReadOnlyCollection<string> moved = [];
        Dictionary<string, JsonElement>? kept = null;
        lock (_gate)
        {
            if (takes == !_refusing) return;
            _refusing = !takes;
            if (_refusing)
            {
                _log?.LogWarning("Harness:Ops:TakeSettings is off: every setting from Ops returns to the machine's");
                _refused = [];
                moved = Apply(new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase));
            }
            else
            {
                _log?.LogInformation("Harness:Ops:TakeSettings is on: the settings kept from Ops apply again");
                kept = _path is null ? [] : StateFile.Read(_path, () => new KeptData(), log: _log).Settings;
            }
        }
        if (kept is not null) Take(kept);
        if (moved.Count > 0) Changed?.Invoke(moved);
    }

    // What the report names: every changeable setting, its value in force, whose it is and its bounds.
    public HarnessSettings View()
    {
        lock (_gate)
        {
            if (_refusing) return new HarnessSettings { Taken = false };
            var values = new JsonObject();
            foreach (var s in _catalogue)
            {
                var node = values;
                foreach (var segment in s.Segments[..^1])
                {
                    if (node[segment] is not JsonObject next)
                    {
                        next = new JsonObject();
                        node[segment] = next;
                    }
                    node = next;
                }
                node[s.Segments[^1]] = JsonSerializer.SerializeToNode(s.InForce(_live), s.Clr, Json);
            }
            return new HarnessSettings
            {
                Taken = true,
                Values = JsonSerializer.SerializeToElement(values, Json),
                FromOps = [.. _taken.Keys.Order(StringComparer.Ordinal)],
                Kinds = _catalogue.GroupBy(s => s.Kind).ToDictionary(g => g.Key, g => g.First().Class),
                Refused = _refused,
            };
        }
    }

    // Under _gate. Each change alone, over the machine's values and the changes before it: the ones that
    // pass are taken, a setting refused keeps the value it has in force.
    (Dictionary<string, JsonElement> Taken, List<RefusedSetting> Refused) Judge(IReadOnlyDictionary<string, JsonElement> settings)
    {
        var taken = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var refused = new List<RefusedSetting>();
        var candidate = Candidate(_live);
        foreach (var s in _catalogue)
        {
            s.Set(candidate, Value(s, _machine[s.Path]));
        }
        foreach (var (path, value) in settings.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!_byPath.TryGetValue(path, out var s))
            {
                refused.Add(new RefusedSetting(path, Unknown(path)));
                continue;
            }
            if (Refusal(s, value, candidate) is { } why)
            {
                refused.Add(new RefusedSetting(s.Path, why));
                if (_taken.TryGetValue(s.Path, out var before) && Refusal(s, before, candidate) is null) taken[s.Path] = before;
                continue;
            }
            taken[s.Path] = value.Clone();
        }
        return (taken, refused);
    }

    // Under _gate. The value a change would set, checked on the candidate: on success it stays there.
    string? Refusal(Setting s, JsonElement value, HarnessOptions candidate)
    {
        object? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize(value, s.Clr, Json);
        }
        catch (JsonException)
        {
            return $"not a {s.Class.Type}";
        }
        if (parsed is null && s.Clr.IsValueType && Nullable.GetUnderlyingType(s.Clr) is null) return $"not a {s.Class.Type}";
        if (parsed is int n && (n < s.Class.Floor || n > s.Class.Ceiling)) return $"{n} is outside {s.Class.Floor}..{s.Class.Ceiling?.ToString() ?? "∞"}";
        if (Negative(value) is { } negative) return $"{negative} is negative";
        if (parsed is List<string> names && names.FirstOrDefault(u => !candidate.Conditions.ContainsKey(u)) is { } unknown) return $"no condition {unknown} on this machine";
        if (parsed is List<string> list && list.Any(string.IsNullOrWhiteSpace)) return "an empty name";
        var before = s.Get(candidate);
        s.Set(candidate, parsed);
        try
        {
            _ = Worker.Compile(candidate);
            return null;
        }
        catch (InvalidOperationException e)
        {
            s.Set(candidate, before);
            return e.Message;
        }
    }

    // Under _gate. The live options moved to the taken set, a path it no longer names back to the
    // machine's; each move said once.
    IReadOnlyCollection<string> Apply(Dictionary<string, JsonElement> taken)
    {
        var moved = new List<string>();
        foreach (var s in _catalogue)
        {
            var target = taken.TryGetValue(s.Path, out var v) ? Text(JsonSerializer.Deserialize(v, s.Clr, Json), s.Clr) : _machine[s.Path];
            var now = Text(s.Get(_live), s.Clr);
            if (target == now) continue;
            s.Set(_live, Value(s, target));
            moved.Add(s.Path);
            _log?.LogInformation("setting {Path}: {Old} → {New} ({Whose})", s.Path, now, target, taken.ContainsKey(s.Path) ? "Ops'" : "the machine's");
        }
        var said = taken.Count != _taken.Count || taken.Any(t => !_taken.TryGetValue(t.Key, out var was) || was.GetRawText() != t.Value.GetRawText());
        _taken = taken;
        if (moved.Count > 0 || said) Interlocked.Increment(ref _version);
        return moved;
    }

    // Under _gate.
    void Keep()
    {
        if (_path is null) return;
        try
        {
            StateFile.Write(_path, new KeptData { Settings = new Dictionary<string, JsonElement>(_taken, StringComparer.OrdinalIgnoreCase) });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log?.LogWarning(e, "{Path} could not be written — the settings from Ops are kept in memory until the next start", _path);
        }
    }

    string Unknown(string path)
    {
        var segments = path.Split('.');
        var (owner, name) = segments switch
        {
            [var top] => (typeof(HarnessOptions), top),
            ["Workers" or "workers", var w, ..] when !_live.Workers.Keys.Contains(w, StringComparer.OrdinalIgnoreCase) => (null, $"no worker {w} on this machine"),
            ["Conditions" or "conditions", var c, ..] when !_live.Conditions.Keys.Contains(c, StringComparer.OrdinalIgnoreCase) => (null, $"no condition {c} on this machine"),
            ["Workers" or "workers", _, "When" or "when", var p] => (typeof(WhenOptions), p),
            ["Workers" or "workers", _, var p] => (typeof(WorkerOptions), p),
            ["Conditions" or "conditions", _, "Use" or "use"] => (null, "a named condition's Use is the machine's own"),
            ["Conditions" or "conditions", _, var p] => (typeof(WhenOptions), p),
            [var top, ..] => (typeof(HarnessOptions), top),
            _ => (null, "no such setting"),
        };
        if (owner is null) return name;
        return OptionClasses.MachineReason(owner, name) is { } reason ? $"the machine's own: it {reason}" : "no such setting";
    }

    static object? Value(Setting s, string text)
    {
        return JsonSerializer.Deserialize(text, s.Clr, Json);
    }

    static string Text(object? value, Type type)
    {
        return JsonSerializer.Serialize(value, type, Json);
    }

    static string? Negative(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.GetDouble() < 0 => value.GetRawText(),
            JsonValueKind.Object => value.EnumerateObject().Select(p => Negative(p.Value)).FirstOrDefault(n => n is not null),
            JsonValueKind.Array => value.EnumerateArray().Select(Negative).FirstOrDefault(n => n is not null),
            _ => null,
        };
    }

    // A copy of the options whose workers and conditions are copies too, for a change to be checked on.
    static HarnessOptions Candidate(HarnessOptions live)
    {
        var o = Shallow(live);
        o.Workers = live.Workers.ToDictionary(p => p.Key, p =>
        {
            var w = Shallow(p.Value);
            w.When = Shallow(p.Value.When);
            return w;
        }, live.Workers.Comparer);
        o.Conditions = live.Conditions.ToDictionary(p => p.Key, p => Shallow(p.Value), live.Conditions.Comparer);
        return o;
    }

    static readonly MethodInfo Clone = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!;

    static T Shallow<T>(T value) where T : class
    {
        return (T)Clone.Invoke(value, null)!;
    }

    // Every setting Ops may change on this machine: the Harness's own, each worker's (a disabled one's
    // too) and each named condition's.
    static List<Setting> Catalogue(HarnessOptions o)
    {
        var all = new List<Setting>();
        foreach (var ((owner, name), kind) in OptionClasses.Ops.OrderBy(p => p.Key.Name, StringComparer.Ordinal))
        {
            var p = owner.GetProperty(name)!;
            if (owner == typeof(HarnessOptions))
            {
                all.Add(new Setting([name], name, kind, p.PropertyType, x => p.GetValue(x), (x, v) => p.SetValue(x, v)));
            }
        }
        foreach (var worker in o.Workers.Keys.Order(StringComparer.Ordinal))
        {
            foreach (var ((owner, name), kind) in OptionClasses.Ops.Where(p => p.Key.Owner == typeof(WorkerOptions)).OrderBy(p => p.Key.Name, StringComparer.Ordinal))
            {
                var p = owner.GetProperty(name)!;
                var w = worker;
                var setting = new Setting(["Workers", w, name], $"Workers.*.{name}", kind, p.PropertyType, x => p.GetValue(x.Workers[w]), (x, v) => p.SetValue(x.Workers[w], v));
                if (name == nameof(WorkerOptions.Minutes))
                {
                    setting = setting with { Default = x => WorkerTypes.All.TryGetValue(x.Workers[w].Type, out var t) ? t.Minutes : null };
                }
                all.Add(setting);
            }
            foreach (var ((owner, name), kind) in OptionClasses.Ops.Where(p => p.Key.Owner == typeof(WhenOptions)).OrderBy(p => p.Key.Name, StringComparer.Ordinal))
            {
                var p = owner.GetProperty(name)!;
                var w = worker;
                all.Add(new Setting(["Workers", w, "When", name], $"Workers.*.When.{name}", kind, p.PropertyType, x => p.GetValue(x.Workers[w].When), (x, v) => p.SetValue(x.Workers[w].When, v)));
            }
        }
        foreach (var condition in o.Conditions.Keys.Order(StringComparer.Ordinal))
        {
            foreach (var ((owner, name), kind) in OptionClasses.Ops.Where(p => p.Key.Owner == typeof(WhenOptions) && p.Key.Name != nameof(WhenOptions.Use)).OrderBy(p => p.Key.Name, StringComparer.Ordinal))
            {
                var p = owner.GetProperty(name)!;
                var c = condition;
                all.Add(new Setting(["Conditions", c, name], $"Conditions.*.{name}", kind, p.PropertyType, x => p.GetValue(x.Conditions[c]), (x, v) => p.SetValue(x.Conditions[c], v)));
            }
        }
        return all;
    }

    sealed record Setting(string[] Segments, string Kind, SettingKind Class, Type Clr, Func<HarnessOptions, object?> Get, Action<HarnessOptions, object?> Set)
    {
        public string Path { get; } = string.Join('.', Segments);

        // A value the worker leaves unset and its type fills (Minutes).
        public Func<HarnessOptions, object?>? Default { get; init; }

        public object? InForce(HarnessOptions o)
        {
            return Get(o) ?? Default?.Invoke(o);
        }
    }

    sealed class KeptData
    {
        public Dictionary<string, JsonElement> Settings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    static readonly JsonSerializerOptions Json = new(JsonSerializerOptions.Web) { PropertyNamingPolicy = null };
}
