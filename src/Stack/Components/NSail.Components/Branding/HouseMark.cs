// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

/// <summary>The product's mark as the routes that serve it: <paramref name="Url"/> for a light
/// page, <paramref name="DarkUrl"/> for a dark one (null, the one mark serves both).</summary>
public sealed record HouseMark(string Url, string? DarkUrl = null);
