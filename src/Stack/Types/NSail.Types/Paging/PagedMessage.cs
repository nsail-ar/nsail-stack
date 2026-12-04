// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;

namespace NSail.Paging;

/// <summary>What a message asking for a <see cref="DataPage{T}"/> declares about the page it
/// wants, once instead of on every list. Zero page size keeps meaning "the caller did not
/// choose" — <see cref="DefaultPageSize"/> answers it — so what the bounds refuse is only what no
/// legitimate caller sends: a negative index and a read that is an export rather than a page.
/// </summary>
public abstract class PagedMessage
{
    /// <summary>The largest page any caller in the tree asks for: a calendar reading a whole
    /// agenda. Past it the caller wants an export, which is a message of its own.</summary>
    public const int MaxPageSize = 1000;

    /// <summary>The last page index whose offset (<c>PageIndex * MaxPageSize</c>) still fits an
    /// int, so <c>Skip(PageIndex * PageSize)</c> never wraps negative.</summary>
    public const int MaxPageIndex = int.MaxValue / MaxPageSize;

    /// <summary>The page size a caller that did not choose one reads.</summary>
    public const int DefaultPageSize = 10;

    [Range(0, MaxPageIndex)]
    public int PageIndex { get; set; }

    [Range(0, MaxPageSize)]
    public int PageSize { get; set; } = DefaultPageSize;

    /// <summary>The total the client already holds for this same filter. A list counts only on
    /// the first page or when this is absent; the client drops it whenever the filter changes.</summary>
    [Range(0, int.MaxValue)]
    public int? KnownTotal { get; set; }
}
