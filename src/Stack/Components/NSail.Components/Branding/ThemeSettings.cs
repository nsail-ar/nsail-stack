// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>Per-user theme; a null <see cref="DarkMode"/> wears <see cref="Brand.DefaultDark"/>,
/// and with that null too the OS colour scheme (live).</summary>
public sealed class ThemeSettings
{
    public bool? DarkMode { get; set; }
}
