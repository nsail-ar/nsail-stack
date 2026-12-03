// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Components;

public sealed class QueryEventArgs : AsyncEventArgs
{
    public int PageIndex { get; init; }

    public int PageSize { get; init; }

    /// <summary>The total the grid already holds for this result set, or null when the server
    /// has to count: a first page, or the first read after a reload.</summary>
    public int? KnownTotal { get; init; }
}
