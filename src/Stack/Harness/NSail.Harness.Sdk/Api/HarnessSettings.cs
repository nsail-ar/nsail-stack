// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;

namespace NSail.Harness.Api;

// The settings a report names for Ops to change. Values holds each one's value in force in the
// shape of the `Harness` section, so a setting's path is its place in it (`Workers` → `verify-pr` →
// `Enabled`); FromOps the paths whose value is Ops' (any other is the machine's); Kinds each
// setting's type and bounds by its path with `*` for a worker's or a condition's name
// (`Workers.*.Max`); Refused what the last replies or the kept file named and was not taken, and
// why. A machine that refuses settings (Taken false) names none.
public sealed class HarnessSettings
{
    public bool Taken { get; init; }
    public JsonElement? Values { get; init; }
    public IReadOnlyList<string> FromOps { get; init; } = [];
    public IReadOnlyDictionary<string, SettingKind> Kinds { get; init; } = new Dictionary<string, SettingKind>();
    public IReadOnlyList<RefusedSetting> Refused { get; init; } = [];
}

// A setting's type (`int`, `int?`, `bool`, `string[]`, `schedule`, `load`, `usage`, `pressure`) and,
// for a number, the least and the most it takes.
public sealed record SettingKind(string Type, long? Floor = null, long? Ceiling = null);

public sealed record RefusedSetting(string Path, string Why);
