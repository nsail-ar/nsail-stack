// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using System.Text.Json.Serialization;

namespace NSail.Harness.Api;

// The settings Ops may change on this Harness, as a report carries them: a table for the Harness's own,
// one for its workers and one for its named conditions. Each names its columns once (their type and
// bounds) and holds a row per worker or condition, so a fleet of them fits a report. All reads them flat.
public sealed class HarnessSettings
{
    // The machine's own file takes no settings from Ops (Harness:Ops:TakeSettings): none is named.
    public bool Refuses { get; init; }

    public IReadOnlyList<SettingsTable> Tables { get; init; } = [];

    // The rows that did not fit the report.
    public int Missing { get; init; }

    // What Ops last sent, or this machine's kept file held, that was not applied: one a hand set later
    // at the machine too.
    public IReadOnlyList<RefusedSetting> Refused { get; init; } = [];

    // The refusals that did not fit the report; the Harness's log says every one.
    public int MissingRefused { get; init; }

    public IEnumerable<HarnessSetting> All()
    {
        foreach (var table in Tables)
        {
            foreach (var row in table.Rows)
            {
                foreach (var (column, i) in table.Columns.Select((c, i) => (c, i)))
                {
                    var path = table.Of.Length == 0 ? column.Name : $"{table.Of}.{row.Name}.{column.Name}";
                    yield return new HarnessSetting(path, column.Type, row.Values[i], row.FromOps?.Contains(i) == true, column.Floor, column.Ceiling);
                }
            }
        }
    }
}

// `Of` is what the rows are of (`Workers`, `Conditions`), empty for the Harness's own one row.
public sealed record SettingsTable(string Of, IReadOnlyList<SettingColumn> Columns, IReadOnlyList<SettingsRow> Rows);

// One setting: its path from the row, its type (SettingType), a number's bounds, whether null clears it,
// and an object's fields.
public sealed record SettingColumn(
    string Name,
    string Type,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Floor = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? Ceiling = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Optional = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<SettingColumn>? Fields = null);

// The values in force by column, and which of the columns hold Ops' value rather than the machine's
// or a hand's.
public sealed record SettingsRow(
    string Name,
    IReadOnlyList<JsonElement> Values,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<int>? FromOps = null);

// One setting read out of its table: its path under `Harness`, as HarnessReply.Settings names it.
public sealed record HarnessSetting(string Path, string Type, JsonElement Value, bool FromOps, double? Floor, double? Ceiling);

public sealed record RefusedSetting(string Path, string Why);

public static class SettingType
{
    public const string Bool = "bool";
    public const string Int = "int";
    public const string Number = "number";
    public const string Text = "text";
    public const string List = "list";
    public const string Object = "object";
}
