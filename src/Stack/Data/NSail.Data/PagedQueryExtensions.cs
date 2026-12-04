// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using NSail.Paging;

namespace NSail.Data;

public static class PagedQueryExtensions
{
    /// <summary>Reads one page of an ordered query. The exact count runs on the first page, when
    /// the client holds no total, or when the page read contradicts the client's total (the data
    /// shrank or grew under it); otherwise the total the client sent is the answer and the page is one query.</summary>
    public static async Task<DataPage<TRow>> ToDataPageAsync<TEntity, TRow>(
        this IOrderedQueryable<TEntity> query,
        PagedMessage message,
        Func<IQueryable<TEntity>, IQueryable<TRow>> project,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(project);

        var pageSize = message.PageSize <= 0 ? 10 : message.PageSize;
        var pageIndex = message.PageIndex;

        var total = pageIndex == 0 ? null : message.KnownTotal;

        if (total is null)
        {
            total = await query.CountAsync(cancellationToken);
        }

        var items = await project(query.Skip(pageIndex * pageSize).Take(pageSize)).ToListAsync(cancellationToken);

        var end = (pageIndex * pageSize) + items.Count;
        var disagrees = end > total.Value || (items.Count < pageSize && end != total.Value);

        if (disagrees && message.KnownTotal is not null && pageIndex > 0)
        {
            total = await query.CountAsync(cancellationToken);
        }

        return new DataPage<TRow>
        {
            Items = items,
            PageIndex = pageIndex,
            PageSize = pageSize,
            TotalCount = total.Value
        };
    }
}
