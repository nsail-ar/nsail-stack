// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Globalization;
using System.Text.RegularExpressions;
using NSail.Metadata;
using NSail.Problems;
using NSail.Text;

namespace NSail.Localization;

/// <summary>Resolves localized strings for the current language (see LanguageProvider) from
/// the shared StringCatalog. A missing key renders as the key itself, so untranslated strings
/// are visible instead of silently guessed.</summary>
public sealed partial class StringManager(StringCatalog catalog, LanguageProvider language, MetadataProvider metadata)
{
    const string EntityArgument = "entity";
    // Identifiers, what the user typed: "1.1" is a code there, not a measure.
    const string ValueArgument = "value";
    const string IdArgument = "id";
    const string InstantArgument = "at";
    const string DatesArgument = "dates";
    const string DatesSeparator = ", ";

    public string Translate(string key, string? fallback = null)
    {
        return Entries.TryGetValue(key, out var value)
            ? value
            : fallback ?? key;
    }

    /// <summary>Count-aware text: one uses the key itself, any other count the ".Plural"
    /// variant, falling back to the key when the variant is absent.</summary>
    public string Translate(string key, int count)
    {
        if (count != 1 && Entries.TryGetValue(key + ".Plural", out var plural))
        {
            return plural;
        }

        return Translate(key);
    }

    /// <summary>Localized text for an enum value ("{Area}.{Enum}.{Value}"), the value's
    /// name as fallback.</summary>
    public string Translate(Enum value)
    {
        ArgumentNullException.ThrowIfNull(value);

        return Translate(metadata.KeyFor(value), value.ToString());
    }

    /// <summary>Localized text for an issue, most specific first: "Problems.{Code}.{Source}"
    /// (the rule or field it is about), then "Problems.{Code}Between" (when both "from" and "to"
    /// travel), then "Problems.{Code}", then the message the sender
    /// already put in it. Named tokens ({max}, {to}) are filled from Arguments, so a
    /// translation may reorder them; the "entity" token is a KEY and resolves to the concept's
    /// label before it is filled, "at" (an ISO instant) to the reader's date and time on their
    /// clock, "dates" (ISO dates) to the reader's short date, and any invariant decimal
    /// ("-30.00") to the reader's decimal separator.</summary>
    public string Translate(Issue issue)
    {
        ArgumentNullException.ThrowIfNull(issue);

        var text = Resolve(issue) ?? issue.Message;

        return Fill(text, Numbers(Concept(issue.Arguments)));
    }

    /// <summary>Localized title for a problem ("Problems.{Code}.Title"), its own title as
    /// fallback. Issues carry the reason; this only names the failure.</summary>
    public string Translate(Problem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);

        return Translate($"Problems.{problem.Code}.Title", problem.Title);
    }

    /// <summary>Localized text for a content key with named tokens ({name}, {number}) filled
    /// from the arguments, so a template is a localized string and never rendered text. A
    /// missing key renders as the key itself, the same visible fallback the single-argument
    /// overload gives.</summary>
    public string Translate(string key, IReadOnlyDictionary<string, string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);

        return Fill(Translate(key), arguments);
    }

    public bool TryTranslate(string key, out string text)
    {
        if (Entries.TryGetValue(key, out var value))
        {
            text = value;
            return true;
        }

        text = string.Empty;
        return false;
    }

    IReadOnlyDictionary<string, string> Entries => catalog.Get(language.Current);

    string? Resolve(Issue issue)
    {
        if (!string.IsNullOrWhiteSpace(issue.Source)
            && Entries.TryGetValue($"Problems.{issue.Code}.{issue.Source}", out var scoped))
        {
            return scoped;
        }

        // A refusal that carries both bounds reads its own row, so a generic sentence that
        // names neither never stands in for one that can.
        if (issue.Arguments is { } arguments
            && arguments.ContainsKey("from") && arguments.ContainsKey("to")
            && Entries.TryGetValue($"Problems.{issue.Code}Between", out var bounded))
        {
            return bounded;
        }

        return Entries.TryGetValue($"Problems.{issue.Code}", out var generic) ? generic : null;
    }

    // BusinessProblem hands the entity over as the key MetadataProvider.KeyFor renders, because
    // the type it was derived from lives in an assembly the browser never loads. A key with no
    // string in the catalog falls back to its last segment — the type's own name — so the worst
    // an untranslated concept can read is "Store", never "Products.Store". The "at" argument
    // travels as ISO 8601 UTC and is read here on the reader's own clock and culture; "dates"
    // travels as ISO calendar dates joined by ", " and is written in the date field's short date.
    // A value that does not read that way reaches the sentence as the wire carried it.
    IReadOnlyDictionary<string, string>? Concept(IReadOnlyDictionary<string, string>? arguments)
    {
        if (arguments is null)
        {
            return arguments;
        }

        var hasEntity = arguments.TryGetValue(EntityArgument, out var key);
        var moment = default(DateTime);
        var hasInstant = arguments.TryGetValue(InstantArgument, out var instant)
            && DateTime.TryParseExact(instant, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out moment);

        var days = default(string);
        var hasDates = arguments.TryGetValue(DatesArgument, out var dates) && TryDates(dates, out days);

        if (!hasEntity && !hasInstant && !hasDates)
        {
            return arguments;
        }

        var localized = new Dictionary<string, string>(arguments, StringComparer.Ordinal);

        if (hasEntity)
        {
            localized[EntityArgument] = Translate(key!, key![(key!.LastIndexOf('.') + 1)..]);
        }

        if (hasInstant)
        {
            localized[InstantArgument] = moment.ToLocalTime().ToString("g", RegionCulture.ForMoments(language));
        }

        if (hasDates)
        {
            localized[DatesArgument] = days!;
        }

        return localized;
    }

    // A decimal the wire carries invariant ("-30.00", "0.25") is written with the reader's
    // decimal separator and otherwise as sent, so a bound reads like the fields beside it.
    IReadOnlyDictionary<string, string>? Numbers(IReadOnlyDictionary<string, string>? arguments)
    {
        if (arguments is null)
        {
            return arguments;
        }

        var separator = RegionCulture.For(language).NumberFormat.NumberDecimalSeparator;
        Dictionary<string, string>? localized = null;

        foreach (var (name, value) in arguments)
        {
            if (name is EntityArgument or InstantArgument or DatesArgument or ValueArgument or IdArgument || !InvariantDecimal().IsMatch(value))
            {
                continue;
            }

            localized ??= new Dictionary<string, string>(arguments, StringComparer.Ordinal);
            localized[name] = value.Replace(".", separator, StringComparison.Ordinal);
        }

        return localized ?? arguments;
    }

    [GeneratedRegex(@"^-?\d+\.\d+$")]
    private static partial Regex InvariantDecimal();

    bool TryDates(string? value, out string? days)
    {
        days = null;

        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        var culture = RegionCulture.For(language);
        var pattern = DateFormatSegments.Pattern(culture);
        var parts = value.Split(DatesSeparator);
        var written = new string[parts.Length];

        for (var index = 0; index < parts.Length; index++)
        {
            if (!DateOnly.TryParseExact(parts[index], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            {
                return false;
            }

            written[index] = day.ToString(pattern, culture);
        }

        days = string.Join(DatesSeparator, written);
        return true;
    }

    static string Fill(string text, IReadOnlyDictionary<string, string>? arguments)
    {
        return NamedTokens.Fill(text, arguments);
    }
}
