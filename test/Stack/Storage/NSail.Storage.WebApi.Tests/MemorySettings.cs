// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Problems;
using NSail.Settings;

namespace NSail.Storage.Tests;

// The settings store, minus the database: Storage reads and writes one row through
// SettingsManager, and what these tests are about is what Storage puts IN that row, and that a
// save is checked against the row the way a real store checks it.
sealed class MemorySettings : SettingsManager
{
    readonly Dictionary<Type, (object Value, uint Version)> _rows = [];

    // A real store mints neither version StoredSettings reserves.
    uint _minted = StoredSettings.NoRow;

    public override Task<StoredSettings<T>> Read<T>(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_rows.TryGetValue(typeof(T), out var row)
            ? new StoredSettings<T> { Value = (T)row.Value, Version = row.Version }
            : new StoredSettings<T>());
    }

    public override Task Save<T>(T value, uint version, CancellationToken cancellationToken = default)
    {
        uint? stored = _rows.TryGetValue(typeof(T), out var row) ? row.Version : null;

        if (!StoredSettings.Admits(version, stored))
        {
            throw new BusinessException(BusinessProblem.Conflict(typeof(T)));
        }

        _rows[typeof(T)] = (value, ++_minted);

        return Task.CompletedTask;
    }
}
