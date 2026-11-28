// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// What a lane's work affects, as the gate would build and test it: the checkout is the slot of the
// running job its holder names, never a path the caller sends.
[HarnessAccess(HarnessAccess.Lease)]
[Http(Post, "api/harness/affected")]
public class GetAffected : IMessage<AffectedWork>
{
    [MaxLength(100)]
    public required string Holder { get; set; }

    // The repository the checkout is of, by its name (`owner/name`); none is the default one.
    [MaxLength(200)]
    public string? Repository { get; set; }
}
