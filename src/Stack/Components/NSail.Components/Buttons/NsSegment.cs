// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Icons;

namespace NSail.Components;

/// <summary>One option of an NsSegmentedControl.</summary>
/// <param name="Value">What the control reports when the option is picked, unique among its options.</param>
/// <param name="Label">The option's word, already translated, and its accessible name where only the icon is drawn.</param>
public sealed record NsSegment<TValue>(TValue Value, string Label)
{
    /// <summary>Drawn before the word, and alone where the control gives its words up. An option
    /// without one keeps its word at every width.</summary>
    public Glyph? Icon { get; init; }
}
