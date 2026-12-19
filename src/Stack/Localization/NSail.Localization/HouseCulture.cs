// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Globalization;

namespace NSail.Localization;

/// <summary>The culture a house prints in: the language's own, with its short date padded in its
/// own order (<see cref="DateFormatSegments.Pattern"/>) and a 24-hour clock. A server puts it on
/// each request (<c>UseHouseCulture</c>); a Wasm client adopts the same instance
/// (<see cref="Languages.Adopt"/>).</summary>
public static class HouseCulture
{
    // One frozen instance per name, never a clone per call: a read-only culture is safe to share
    // across threads, and a stable reference is what a vendor component compares.
    static readonly ConcurrentDictionary<string, CultureInfo> _cultures = new(StringComparer.OrdinalIgnoreCase);

    public static CultureInfo For(string name)
    {
        ArgumentNullException.ThrowIfNull(name);

        return _cultures.GetOrAdd(name, Build);
    }

    static CultureInfo Build(string name)
    {
        var culture = new CultureInfo(name, useUserOverride: false);

        culture.DateTimeFormat.ShortDatePattern = DateFormatSegments.Pattern(culture);
        culture.DateTimeFormat.ShortTimePattern = "HH:mm";
        culture.DateTimeFormat.LongTimePattern = "HH:mm:ss";

        return CultureInfo.ReadOnly(culture);
    }
}
