// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Problems;
using NSail.Settings;
using System.Text.Json;

namespace NSail.Storage.Tests;

// The settings store, minus the database: Storage reads and writes one row through
// SettingsManager, and what these tests are about is what Storage puts IN that row, and that a
// save is checked against the row the way a real store checks it. The row is kept as JSON, as a
// store keeps it, so a value read and changed by a save that is then refused leaves no trace.
sealed class MemorySettings : SettingsManager
{
    readonly Dictionary<Type, (string Json, uint Version)> _rows = [];

    // Postgres' first normal transaction id, so the fake mints what a real store does and never
    // a version StoredSettings reserves.
    uint _minted = 2;

    public override Task<StoredSettings<T>> Read<T>(CancellationToken cancellationToken = default)
    {
        return Task.FromResult(_rows.TryGetValue(typeof(T), out var row)
            ? new StoredSettings<T> { Value = JsonSerializer.Deserialize<T>(row.Json)!, Version = row.Version }
            : new StoredSettings<T>());
    }

    public override Task Save<T>(T value, uint version, CancellationToken cancellationToken = default)
    {
        uint? stored = _rows.TryGetValue(typeof(T), out var row) ? row.Version : null;

        if (!StoredSettings.Admits(version, stored))
        {
            throw new BusinessException(BusinessProblem.Conflict(typeof(T)));
        }

        _rows[typeof(T)] = (JsonSerializer.Serialize(value), ++_minted);

        return Task.CompletedTask;
    }
}
