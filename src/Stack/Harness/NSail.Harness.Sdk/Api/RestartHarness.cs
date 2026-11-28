// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// A deploy: the harness stops by itself once what runs has ended, for its supervisor to start the new
// binary. Until then it starts only what is due to end before the jobs already running, so the drain
// is as long as the longest of those and no longer. Within, in minutes, is a hand's harder bound: past
// it what still runs is cut, each job putting its story back as on any stop. A resume does not call it off.
[Http(Post, "api/harness/restart")]
public class RestartHarness : IMessage
{
    [MaxLength(200)]
    public string? Why { get; set; }

    [Range(1, 1440)]
    public int? Within { get; set; }
}
