// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components.Forms;

namespace NSail.Components;

// The fields of a form that track their own answer as the person types: one refused when it was
// left, or a whole-value act (a submit arms through the validator's and each field's own flag). A clean blur arms nothing, so a
// box left right and retyped stays quiet. Kept on the EditContext, which the fields and the
// validator share, so neither needs to know the other.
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

    public static void Add(EditContext context, FieldIdentifier field)
    {
        Of(context).Fields.Add(field);
    }

    // A blur is no edit: it travels apart from NotifyFieldChanged, which lights the dirty flag
    // and lifts an anchored refusal.
    public static void Leave(EditContext context, FieldIdentifier field)
    {
        Of(context).Heard?.Invoke(field);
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
