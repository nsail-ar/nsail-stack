// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Components;

namespace NSail.Components;

/// <summary>The key cap a worded button draws after its word: the chord it answers, on its face
/// (ns-mud.css, THE KEY CAP).</summary>
// A helper and not a .razor component: a component's generated class is public, so the cap would
// become a piece a product can place on its own, and it belongs to the faces that draw it.
static class NsKeyCap
{
    const string Modifier = "Ctrl+";

    /// <summary>Nothing for a button with no chord. The key is written as attributes the
    /// stylesheet paints and never as text, so the button's text stays its word to anything
    /// that reads it; the cap is aria-hidden besides, the claim being the button's
    /// aria-keyshortcuts already (NsKeys.Declare). A chord opening with Ctrl carries the Mac's
    /// spelling too, where the same chord is pressed with ⌘ (ns.js, chordOf).</summary>
    public static RenderFragment? Draw(string? chord)
    {
        if (chord is not { Length: > 0 })
        {
            return null;
        }

        var mac = chord.StartsWith(Modifier, StringComparison.Ordinal) ? $"⌘{chord[Modifier.Length..]}" : null;

        return builder =>
        {
            builder.OpenElement(0, "kbd");
            builder.AddAttribute(1, "class", "ns-chord");
            builder.AddAttribute(2, "aria-hidden", "true");
            builder.AddAttribute(3, "data-key", chord);
            builder.AddAttribute(4, "data-key-mac", mac);
            builder.CloseElement();
        };
    }
}
