// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using System.Text.Json.Serialization;

namespace NSail.Harness.Api;

// What Ops answers a report with: the rulings it answered, for this Harness to post, the settings it
// changes here and the last pause or resume made there.
public sealed class HarnessReply
{
    public IReadOnlyList<RulingAnswer>? Answers { get; init; }

    // Every setting Ops holds over this machine's, by its path under `Harness`: one left out returns to
    // the machine's own, an empty set returns them all, and null says nothing of them.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyDictionary<string, JsonElement>? Settings { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public HarnessAct? Act { get; init; }
}
