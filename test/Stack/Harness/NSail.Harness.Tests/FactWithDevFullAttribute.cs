// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Tests;

// A fact about a full disk, read through /dev/full (every write fails with ENOSPC): skipped where there is none.
public sealed class FactWithDevFullAttribute : FactAttribute
{
    public FactWithDevFullAttribute()
    {
        Skip = File.Exists("/dev/full") ? null : "needs /dev/full";
    }
}
