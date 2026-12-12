// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;

namespace NSail.Components;

public partial class NsEmailField
{
    // The box renders InputType.Email, which the browser refuses for its format whatever the bound
    // member declares, and NsForm's novalidate withdraws that gate. The rule is the box's own, the
    // one the wire's [EmailAddress] says at the other end, so the refusal rides the same submit as
    // every other field's instead of arriving a round later from the server. Posted through
    // GetOwnProblem only, for NsUrlField's reason: it is read off Value, not off a keystroke.
    protected override string? GetOwnProblem()
    {
        var typed = Value?.Trim();

        if (string.IsNullOrEmpty(typed) || EmailAddress.IsValid(typed))
        {
            return null;
        }

        return Strings.Translate("Problems.InvalidFormat");
    }

    static readonly EmailAddressAttribute EmailAddress = new();
}
