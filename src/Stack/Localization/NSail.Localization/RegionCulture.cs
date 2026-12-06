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
    /// app's language, so the date and time patterns an app sets on it are the ones printed;
    /// otherwise <see cref="For"/>.</summary>
    // Text only, never a vendor Culture parameter: an app's ambient culture can be a fresh clone
    // per request, which is the reference churn For exists to avoid. The match is on the
    // two-letter language because an app sets its patterns on a neutral culture.
    public static CultureInfo ForMoments(LanguageProvider language)
    {
        var ambient = CultureInfo.CurrentCulture;

        return string.Equals(ambient.TwoLetterISOLanguageName, language.Current, StringComparison.OrdinalIgnoreCase) ? ambient : For(language);
    }
}
