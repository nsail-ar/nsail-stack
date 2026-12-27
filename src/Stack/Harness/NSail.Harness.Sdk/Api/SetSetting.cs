// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NSail.Harness.Api;

// One setting Ops may change, set by a hand at the machine: judged as one of Ops', in force on the next
// pass, kept across a restart, and over Ops' until Ops sets it later. One refused is an error with its reason.
[Http(Post, "api/harness/settings")]
public class SetSetting : IMessage<SettingInForce>
{
    // Its path under `Harness`, as HarnessReply.Settings names it.
    [MaxLength(200)]
    public required string Path { get; set; }

    // A JSON null clears a setting that may be unset; no value at all is refused.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Value { get; set; }

    // Who asked; "a hand" when empty.
    [MaxLength(100)]
    public string? By { get; set; }
}

public sealed record SettingInForce(string Path, JsonElement Value);
