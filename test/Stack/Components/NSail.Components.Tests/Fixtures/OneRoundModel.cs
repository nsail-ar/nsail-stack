// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;
using NSail.Messaging.Runtime.Validation;

namespace NSail.Components.Tests.Fixtures;

// Every source a refusal comes from, one member each: a required masked document refused by
// its attribute, a name required by the field, a date bounded by [NotFuture] and a mailbox that
// declares nothing, whose rule its caller hands the field.
public sealed class OneRoundModel
{
    [Required]
    [RegularExpression("^[0-9]{7,8}$")]
    public string? Document { get; set; }

    public string? Name { get; set; }

    [NotFuture]
    public DateOnly? Birth { get; set; }

    public string? Email { get; set; }
}
