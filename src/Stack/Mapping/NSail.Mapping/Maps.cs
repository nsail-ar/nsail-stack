// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Mapping;

/// <summary>The few shapes generated code needs that are not about entities.</summary>
public static class Maps
{
    /// <summary>One level deeper into the graph. Where the thread's stack is running short the
    /// rest of the walk continues on a fresh one, so a deep graph costs heap instead of
    /// overflowing — an overflow cannot be caught and would take the process down.</summary>
    public static async ValueTask Descend()
    {
        if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack())
        {
            await Task.Yield();
        }
    }

    /// <summary>The text read as a <typeparamref name="T"/> in the invariant culture; a text that
    /// is none is the caller's invalid input, not a crash. A date-time text with no zone is read
    /// as UTC and one with a zone is converted to it, so the server's zone never shifts it.</summary>
    public static T ParseValue<T>(string text, string field)
        where T : IParsable<T>
    {
        var culture = System.Globalization.CultureInfo.InvariantCulture;

        if (typeof(T) == typeof(DateTime))
        {
            if (DateTime.TryParse(text, culture, ZoneStyles, out var moment))
            {
                return (T)(object)moment;
            }

            throw Invalid(field);
        }

        if (typeof(T) == typeof(DateTimeOffset))
        {
            if (DateTimeOffset.TryParse(text, culture, ZoneStyles, out var moment))
            {
                return (T)(object)moment;
            }

            throw Invalid(field);
        }

        if (T.TryParse(text, culture, out var value))
        {
            return value;
        }

        throw Invalid(field);
    }

    const System.Globalization.DateTimeStyles ZoneStyles =
        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal;

    /// <summary>The text read as an enum member, by name or number, ignoring case; a number or
    /// list that names no member of a non-flags enum is invalid, not stored.</summary>
    public static T ParseEnum<T>(string text, string field)
        where T : struct, Enum
    {
        if (Enum.TryParse<T>(text, true, out var value)
            && (EnumShape<T>.IsFlags || (Enum.IsDefined(value) && !text.Contains(','))))
        {
            return value;
        }

        throw Invalid(field);
    }

    static class EnumShape<T>
        where T : struct, Enum
    {
        public static readonly bool IsFlags = typeof(T).IsDefined(typeof(FlagsAttribute), false);
    }

    static Exception Invalid(string field)
    {
        return NSail.Problems.InputProblem.For<object>().InvalidFormat(field);
    }

    /// <summary>A new list of mapped items, in the source's order; null for no source. A list of
    /// plain values or objects has no identity to merge by, so it is rebuilt.</summary>
    public static async Task<List<TTarget>?> List<TSource, TTarget>(IEnumerable<TSource>? source, Func<TSource, Task<TTarget>> map)
    {
        ArgumentNullException.ThrowIfNull(map);

        if (source is null)
        {
            return null;
        }

        var result = new List<TTarget>();

        foreach (var item in source)
        {
            result.Add(await map(item).ConfigureAwait(false));
        }

        return result;
    }

    /// <summary>The items added to a collection of the target's own type, for a member typed as
    /// a collection a list cannot stand in for; null for no items.</summary>
    public static TCollection? Fill<TCollection, TItem>(TCollection collection, IEnumerable<TItem>? items)
        where TCollection : class, ICollection<TItem>
    {
        ArgumentNullException.ThrowIfNull(collection);

        if (items is null)
        {
            return null;
        }

        foreach (var item in items)
        {
            collection.Add(item);
        }

        return collection;
    }
}
