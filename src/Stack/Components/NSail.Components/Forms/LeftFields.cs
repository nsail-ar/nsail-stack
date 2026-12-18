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

    sealed class Held
    {
        public readonly HashSet<FieldIdentifier> Fields = new();
        public Action<FieldIdentifier>? Heard;
    }

    public static bool Has(EditContext context, FieldIdentifier field)
    {
        return context.Properties.TryGetValue(Key, out var held) && ((Held)held).Fields.Contains(field);
    }

    /// <summary>Marks the field left and, the first time, tells whoever listens. It travels apart
    /// from NotifyFieldChanged: a blur is no edit, so it must not light the dirty flag or lift an
    /// anchored refusal, which both ride that event.</summary>
    public static bool Add(EditContext context, FieldIdentifier field)
    {
        var held = Of(context);

        return held.Fields.Add(field);
    }

    public static void Leave(EditContext context, FieldIdentifier field)
    {
        var held = Of(context);

        if (held.Fields.Add(field))
        {
            held.Heard?.Invoke(field);
        }
    }

    public static void Listen(EditContext context, Action<FieldIdentifier> heard)
    {
        Of(context).Heard += heard;
    }

    public static void Forget(EditContext context, Action<FieldIdentifier> heard)
    {
        Of(context).Heard -= heard;
    }

    static Held Of(EditContext context)
    {
        if (!context.Properties.TryGetValue(Key, out var held))
        {
            held = new Held();
            context.Properties[Key] = held;
        }

        return (Held)held;
    }
}
