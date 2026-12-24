// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Locks;

// One story, one job at a time, across every harness: what decides who builds a story. The board's
// lock labels are what people see; this is what is atomic.
public interface IStoryLock
{
    // True when this caller now holds the story.
    Task<bool> TryAcquire(int story, LockHolder holder, CancellationToken ct = default);

    Task<LockHolder?> Holder(int story, CancellationToken ct = default);

    // Deletes the lock only while `owner` still holds it; false when it did not. A lock that changed
    // hands after it was read is left as its new holder wrote it, and answers false.
    Task<bool> Release(int story, LockHolder owner, CancellationToken ct = default);

    // Rewrites the lock as `owner` (its At the moment its job last showed alive) only while it still
    // holds it; false when it did not, a lock gone stays gone, and one that changed hands after it was
    // read is left as its new holder wrote it.
    Task<bool> Renew(int story, LockHolder owner, CancellationToken ct = default);

    // Every story held, with the machine that holds it.
    Task<IReadOnlyDictionary<int, string>> Holders(CancellationToken ct = default);

    // A lock that is no story's, by name: a product's cut (`release-web`), one harness's at a time
    // across the fleet. Taken, released and listed as a story's is.
    Task<bool> TryAcquire(string name, LockHolder holder, CancellationToken ct = default);
    Task<bool> Release(string name, LockHolder owner, CancellationToken ct = default);
    Task<bool> Renew(string name, LockHolder owner, CancellationToken ct = default);
    Task<IReadOnlyDictionary<string, LockHolder>> Named(CancellationToken ct = default);
}
