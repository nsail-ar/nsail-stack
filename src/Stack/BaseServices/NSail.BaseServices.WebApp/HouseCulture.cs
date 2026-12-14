// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using System.Globalization;

namespace NSail.BaseServices.WebApp;

static class HouseCulture
{
    // One frozen instance per name, never a clone per request: a read-only culture is safe to
    // share across threads, and a stable reference is what a vendor component compares.
    static readonly ConcurrentDictionary<string, CultureInfo> _cultures = new(StringComparer.OrdinalIgnoreCase);

    public static CultureInfo For(CultureInfo requested)
    {
        return _cultures.GetOrAdd(requested.Name, _ => Build(requested));
    }

    static CultureInfo Build(CultureInfo requested)
    {
        var culture = new CultureInfo(requested.Name, useUserOverride: false);

        culture.DateTimeFormat.ShortDatePattern = "dd/MM/yyyy";
        culture.DateTimeFormat.ShortTimePattern = "HH:mm";

        return CultureInfo.ReadOnly(culture);
    }
}
