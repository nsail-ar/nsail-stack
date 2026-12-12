// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;
using NSail.Messaging.Runtime.Validation;

namespace NSail.Components.Tests.Fixtures;

// A required text, a date bounded by [NotFuture] and a mailbox that declares no rule: the three
// kinds of refusal a form has to say in one submit.
public sealed class OneRoundModel
{
    [Required]
    public string? Document { get; set; }

    [NotFuture]
    public DateOnly? Birth { get; set; }

    public string? Email { get; set; }
}
