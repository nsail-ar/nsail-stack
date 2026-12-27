// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;

namespace NSail.Harness.Api;

// What Ops answers a report with: the rulings it answered, for this Harness to post; the settings it
// holds for this machine, by their path under `Harness` (`Builds`, `Workers.verify-pr.Enabled`), the
// whole set each time (an empty one returns every setting to the machine's; null says nothing); and
// its most recent pause or resume.
public sealed class HarnessReply
{
    public IReadOnlyList<RulingAnswer>? Answers { get; init; }
    public IReadOnlyDictionary<string, JsonElement>? Settings { get; init; }
    public OpsAct? Act { get; init; }
}
