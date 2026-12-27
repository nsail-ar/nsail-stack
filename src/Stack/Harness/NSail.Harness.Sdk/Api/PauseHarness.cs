// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// Nothing new starts until a resume; what runs goes on.
[Http(Post, "api/harness/pause")]
public class PauseHarness : IMessage
{
    public const int MaxWhy = 200;

    [MaxLength(MaxWhy)]
    public string? Why { get; set; }
}
