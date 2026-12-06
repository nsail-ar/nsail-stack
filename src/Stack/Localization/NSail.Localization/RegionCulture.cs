// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;

namespace NSail.Localization;

// A vendor formatter (currency symbol, date pattern) needs a real region: the app's own
// language is a neutral two-letter code (LanguageProvider, translation lookup only), and a
// neutral culture's format info carries no region-specific pattern. This is the one place
// the app language maps to a region, not one per field.
public static class RegionCulture
{
    static readonly Dictionary<string, string> _regions = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en"] = "en-US",
        ["es"] = "es-AR",
    };

    // GetCultureInfo (not "new CultureInfo") returns the runtime's cached, read-only instance:
    // the SAME reference on every call for a given name. MudBlazor's own Culture parameter
    // change-detection compares by reference, so a fresh instance every render reads as a
    // constant change and drives the vendor into a render loop that fights the user's typing.
    public static CultureInfo For(LanguageProvider language)
    {
        return _regions.TryGetValue(language.Current, out var name) ? CultureInfo.GetCultureInfo(name) : CultureInfo.CurrentCulture;
    }

    /// <summary>The culture a moment is written in as text: the ambient culture when it speaks the
    /// app's language and its short date or time pattern differs from that culture's stock one;
    /// otherwise <see cref="For"/>.</summary>
    // Text only, never a vendor Culture parameter: an app's ambient culture can be a fresh clone
    // per request, which is the reference churn For exists to avoid. The match is on the
    // two-letter language because an app sets its patterns on a neutral culture, and the Stack
    // itself installs the language's bare neutral culture as ambient on every request and job:
    // only patterns that differ from that culture's own are the app's, else the region decides.
    public static CultureInfo ForMoments(LanguageProvider language)
    {
        var ambient = CultureInfo.CurrentCulture;

        if (!string.Equals(ambient.TwoLetterISOLanguageName, language.Current, StringComparison.OrdinalIgnoreCase))
        {
            return For(language);
        }

        var stock = CultureInfo.GetCultureInfo(ambient.Name).DateTimeFormat;
        var set = ambient.DateTimeFormat;

        return set.ShortDatePattern != stock.ShortDatePattern || set.ShortTimePattern != stock.ShortTimePattern ? ambient : For(language);
    }
}
