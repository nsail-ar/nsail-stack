// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// One running job, ended as a host's stop ends it: its seat is cut, its story goes back to its stage with
// nothing said or counted against it, its lock is released and what it committed is pushed. Nothing else
// running is touched; an id that is not running is not found.
[Http(Post, "api/harness/runs/{id}/stop")]
public class StopJob : IMessage
{
    [AsRoute]
    [MaxLength(50)]
    public required string Id { get; set; }
}
