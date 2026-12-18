// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components.Forms;

namespace NSail.Components;

/// <summary>The fields of a form the person has left, which is the other moment besides a submit
/// at which a field owes the form its refusal. Kept on the EditContext, which the fields and the
/// validator share, so neither needs to know the other.</summary>
static class LeftFields
{
    static readonly object Key = new();

    public static bool Has(EditContext context, FieldIdentifier field)
    {
        return context.Properties.TryGetValue(Key, out var held) && ((HashSet<FieldIdentifier>)held).Contains(field);
    }

    public static bool Add(EditContext context, FieldIdentifier field)
    {
        if (!context.Properties.TryGetValue(Key, out var held))
        {
            held = new HashSet<FieldIdentifier>();
            context.Properties[Key] = held;
        }

        return ((HashSet<FieldIdentifier>)held).Add(field);
    }
}
