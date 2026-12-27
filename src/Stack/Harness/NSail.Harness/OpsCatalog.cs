// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections;
using System.Reflection;
using System.Text.Json;
using NSail.Harness.Api;
using NSail.Harness.Workers;

namespace NSail.Harness;

// A value Ops sent, or a hand set, that this Harness does not take, and why.
sealed class SettingRefused(string why) : Exception(why);

// One setting Ops may change, by the properties that lead to it from its table's row.
sealed record OpsColumn(string Name, IReadOnlyList<PropertyInfo> Steps, FromOpsAttribute Bounds)
{
    PropertyInfo Leaf => Steps[^1];

    public Type Type => Nullable.GetUnderlyingType(Leaf.PropertyType) ?? Leaf.PropertyType;

    // Whether null is a value of it: the setting is then unset.
    public bool Optional { get; } = Nullable.GetUnderlyingType(Steps[^1].PropertyType) is not null
        || new NullabilityInfoContext().Create(Steps[^1]).WriteState == NullabilityState.Nullable;

    public object? Get(object row)
    {
        return Leaf.GetValue(Owner(row));
    }

    public void Set(object row, object? value)
    {
        Leaf.SetValue(Owner(row), value);
    }

    object Owner(object row)
    {
        return Steps.SkipLast(1).Aggregate(row, (at, step) => step.GetValue(at)!);
    }
}

// A table of them: the options' own one row, or a row per entry of a dictionary of options.
sealed record OpsTable(string Of, PropertyInfo? Rows, IReadOnlyList<OpsColumn> Columns)
{
    public IEnumerable<(string Name, object Row)> RowsOf(HarnessOptions options)
    {
        if (Rows is null) return [("", options)];
        var rows = (IDictionary)Rows.GetValue(options)!;
        return rows.Keys.Cast<string>().Order(StringComparer.Ordinal).Select(name => (name, rows[name]!));
    }

    public string PathOf(string row, OpsColumn column)
    {
        return Rows is null ? column.Name : $"{Of}.{row}.{column.Name}";
    }
}

// Every option of the Harness by its class (FromOps or MachineOwn), read off the option classes. A
// property with neither is a container to walk into: options of ours, or a dictionary of them.
static class OpsCatalog
{
    // The longest text, list or refused name read off a reply.
    const int MaxText = 200;

    static readonly List<(string Path, string Why)> Own = [];

    public static IReadOnlyList<OpsTable> Tables { get; } = Discover();

    static List<OpsTable> Discover()
    {
        var own = new List<OpsColumn>();
        var tables = new List<OpsTable>();
        Walk(typeof(HarnessOptions), "", [], own, (property, row) =>
        {
            var columns = new List<OpsColumn>();
            Walk(row, $"{property.Name}.*", [], columns, null);
            // A condition brings no other one: only a worker's When reads a Use.
            if (row == typeof(WhenOptions)) columns.RemoveAll(c => c.Name == nameof(WhenOptions.Use));
            tables.Add(new OpsTable(property.Name, property, columns));
        });
        return [new OpsTable("", null, own), .. tables];
    }

    static void Walk(Type type, string path, IReadOnlyList<PropertyInfo> steps, List<OpsColumn> columns, Action<PropertyInfo, Type>? table)
    {
        foreach (var property in Bound(type))
        {
            IReadOnlyList<PropertyInfo> to = [.. steps, property];
            if (property.GetCustomAttribute<FromOpsAttribute>() is { } bounds)
            {
                columns.Add(new OpsColumn(string.Join('.', to.Select(s => s.Name)), to, bounds));
            }
            else if (property.GetCustomAttribute<MachineOwnAttribute>() is { } mark)
            {
                Own.Add((path.Length == 0 ? property.Name : $"{path}.{property.Name}", mark.Why));
            }
            else if (EntriesOf(property.PropertyType) is { } entry)
            {
                table?.Invoke(property, entry);
            }
            else if (IsOptions(property.PropertyType))
            {
                Walk(property.PropertyType, path.Length == 0 ? property.Name : $"{path}.{property.Name}", to, columns, table);
            }
        }
    }

    // What the configuration's binder writes.
    public static IEnumerable<PropertyInfo> Bound(Type type)
    {
        return type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.SetMethod is { IsPublic: true } && p.GetIndexParameters().Length == 0);
    }

    // The options a dictionary of them holds; null for any other type.
    public static Type? EntriesOf(Type type)
    {
        return type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Dictionary<,>) && IsOptions(type.GetGenericArguments()[1]) ? type.GetGenericArguments()[1] : null;
    }

    public static bool IsOptions(Type type)
    {
        return type is { IsClass: true, IsGenericType: false } && type.Assembly == typeof(HarnessOptions).Assembly;
    }

    // The table, row and column a path names among those options, or why it names none.
    public static (OpsTable Table, string Row, OpsColumn Column) Find(HarnessOptions options, string path)
    {
        foreach (var table in Tables)
        {
            foreach (var column in table.Columns)
            {
                if (table.Rows is null)
                {
                    if (column.Name == path) return (table, "", column);
                    continue;
                }
                var head = $"{table.Of}.";
                var tail = $".{column.Name}";
                if (!path.StartsWith(head, StringComparison.Ordinal) || !path.EndsWith(tail, StringComparison.Ordinal) || path.Length <= head.Length + tail.Length) continue;
                var name = path[head.Length..^tail.Length];
                if (table.RowsOf(options).Any(r => r.Name == name)) return (table, name, column);
            }
        }
        if (Own.FirstOrDefault(o => Under(path, o.Path)) is { Why: { } why }) throw new SettingRefused($"the machine's own: {why}");
        throw new SettingRefused("this Harness has no such setting");
    }

    // `Bash` and all under it; for a row's, `Workers.*.Command` by any name.
    static bool Under(string path, string own)
    {
        if (own.IndexOf(".*.", StringComparison.Ordinal) is var star and > 0)
        {
            return path.StartsWith(own[..(star + 1)], StringComparison.Ordinal) && $"{path[star..]}.".Contains($"{own[(star + 2)..]}.", StringComparison.Ordinal);
        }
        return path == own || path.StartsWith($"{own}.", StringComparison.Ordinal);
    }

    public static string TypeOf(Type type)
    {
        return type == typeof(bool) ? SettingType.Bool
            : type == typeof(int) ? SettingType.Int
            : type == typeof(double) ? SettingType.Number
            : type == typeof(string) ? SettingType.Text
            : type == typeof(List<string>) ? SettingType.List
            : SettingType.Object;
    }

    public static SettingColumn Wire(OpsColumn column)
    {
        var number = column.Type == typeof(int) || column.Type == typeof(double);
        return new SettingColumn(column.Name, TypeOf(column.Type), number ? column.Bounds.Floor : null, number ? column.Bounds.Ceiling : null, column.Optional,
            TypeOf(column.Type) == SettingType.Object ? [.. FieldsOf(column.Type).Select(Wire)] : null);
    }

    static IEnumerable<OpsColumn> FieldsOf(Type type)
    {
        return Bound(type).Select(p => new OpsColumn(p.Name, [p], p.GetCustomAttribute<FromOpsAttribute>()
            ?? throw new InvalidOperationException($"{type.Name}.{p.Name} is part of a setting of Ops' and has no FromOps")));
    }

    // The value a column takes from what Ops sent or a hand set.
    public static object? Parse(OpsColumn column, JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Undefined) throw new SettingRefused("it needs a value");
        if (value.ValueKind == JsonValueKind.Null) return column.Optional ? null : throw new SettingRefused("it needs a value");
        if (column.Type == typeof(bool))
        {
            return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : throw new SettingRefused("it is true or false");
        }
        if (column.Type == typeof(int))
        {
            if (value.ValueKind != JsonValueKind.Number || !double.IsInteger(value.GetDouble()) && double.IsFinite(value.GetDouble())) throw new SettingRefused("it is a whole number");
            return (int)Within(column, value.GetDouble());
        }
        if (column.Type == typeof(double))
        {
            return value.ValueKind == JsonValueKind.Number ? Within(column, value.GetDouble()) : throw new SettingRefused("it is a number");
        }
        if (column.Type == typeof(string)) return Text(value);
        if (column.Type == typeof(List<string>))
        {
            if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() > MaxText) throw new SettingRefused($"it is a list of up to {MaxText} names");
            var names = value.EnumerateArray().Select(Text).ToList();
            if (names.Any(string.IsNullOrWhiteSpace) || names.Distinct(StringComparer.Ordinal).Count() < names.Count) throw new SettingRefused("it is a list of names, none blank or repeated");
            return names;
        }
        return Object(column, value);
    }

    static object Object(OpsColumn column, JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new SettingRefused("it is an object");
        var made = Activator.CreateInstance(column.Type)!;
        var fields = FieldsOf(column.Type).ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var given in value.EnumerateObject())
        {
            if (!fields.Remove(given.Name, out var field)) throw new SettingRefused($"it takes {string.Join(", ", FieldsOf(column.Type).Select(f => f.Name))}, each once");
            try
            {
                field.Set(made, Parse(field, given.Value));
            }
            catch (SettingRefused e)
            {
                throw new SettingRefused($"{field.Name}: {e.Message}");
            }
        }
        return made;
    }

    static string Text(JsonElement value)
    {
        return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= MaxText } text && !text.Any(char.IsControl) ? text
            : throw new SettingRefused($"it is text of up to {MaxText} characters");
    }

    static double Within(OpsColumn column, double value)
    {
        var (floor, ceiling) = (column.Bounds.Floor, column.Bounds.Ceiling);
        if (double.IsFinite(value) && value >= floor && value <= ceiling) return value;
        throw new SettingRefused(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"it is between {floor:0.##} and {ceiling:0.##}"));
    }

    // What a value is wrong for whatever worker holds it, one that is off included.
    public static void Check(HarnessOptions options, OpsColumn column, object? value)
    {
        if (value is null) return;
        var when = new WhenOptions();
        switch (value)
        {
            case List<string> uses when column.Name.EndsWith(nameof(WhenOptions.Use), StringComparison.Ordinal):
                if (uses.FirstOrDefault(u => !options.Conditions.ContainsKey(u)) is { } unknown) throw new SettingRefused($"this machine defines no condition {unknown}");
                return;
            case ScheduleCondition schedule:
                when.Schedule = schedule;
                break;
            case LoadCondition load:
                when.Cpu = load;
                break;
            case UsageCondition usage:
                when.Usage = usage;
                break;
            default:
                return;
        }
        if (Conditions.Problems(column.Name, when).FirstOrDefault() is { } problem) throw new SettingRefused(problem);
    }
}
