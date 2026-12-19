// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Settings;

/// <summary>A settings value and the version of the row it was read at — the shape a settings
/// SCREEN reads, so its save can name the row it was looking at. The version is opaque: it is
/// carried back into the save that follows and compared by the store, never read, ordered or
/// interpreted by the screen holding it. A read that found no row answers
/// <see cref="StoredSettings.NoRow"/>.</summary>
public sealed record StoredSettings<T>
    where T : class, new()
{
    public T Value { get; init; } = new();

    public uint Version { get; init; } = StoredSettings.NoRow;

    // The same courtesy DataPage<T> extends to a bare list: a caller with a value and no row
    // behind it — a harness answering a screen's read, a default nobody has saved — says so by
    // handing over the value, and gets the version that means "no row".
    public static implicit operator StoredSettings<T>(T value)
    {
        return new StoredSettings<T> { Value = value };
    }
}

/// <summary>The two versions a store never mints, and the rule every store applies to a save.</summary>
public static class StoredSettings
{
    // Both are below the first transaction id Postgres hands a row (0 is invalid, 1 the
    // bootstrap's, normal ids start at 3), so an xmin version is never either; a store minting
    // its own versions has to skip them too.
    /// <summary>The caller holds no version: the write is unconditional. A background writer's
    /// answer, never a form's.</summary>
    public const uint Unconditional = 0;

    /// <summary>The form read no row: the save creates one, and is refused once a row exists.</summary>
    public const uint NoRow = 1;

    /// <summary>Whether a save carrying <paramref name="version"/> may write over the row stored
    /// at <paramref name="stored"/> (null when there is none). A store that refuses answers the
    /// same Conflict for a stale version and for <see cref="NoRow"/> over a row.</summary>
    public static bool Admits(uint version, uint? stored)
    {
        if (version == Unconditional || stored is null)
        {
            return true;
        }

        return version != NoRow && version == stored;
    }
}
