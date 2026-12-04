// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using NSail.Paging;

namespace NSail.Data;

public static class PagedQueryExtensions
{
    /// <summary>Reads one page of an ordered query. The exact count runs on the first page or when
    /// the client holds no total. A later page with the client's total reads one row past the page
    /// in the same query: a page that ends the list sets the total itself, and an empty page or a
    /// row past a total it has reached (the data shrank or grew under it) recounts.</summary>
    public static async Task<DataPage<TRow>> ToDataPageAsync<TEntity, TRow>(
        this IOrderedQueryable<TEntity> query,
        PagedMessage message,
        Func<IQueryable<TEntity>, IQueryable<TRow>> project,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(project);

        var pageSize = message.PageSize <= 0 ? PagedMessage.DefaultPageSize : message.PageSize;
        var pageIndex = message.PageIndex;
        var skip = pageIndex * pageSize;
        var known = pageIndex == 0 ? null : message.KnownTotal;

        if (known is null)
        {
            var counted = await query.CountAsync(cancellationToken);
            var page = await project(query.Skip(skip).Take(pageSize)).ToListAsync(cancellationToken);

            return Page(page, pageIndex, pageSize, counted);
        }

        var items = await project(query.Skip(skip).Take(pageSize + 1)).ToListAsync(cancellationToken);
        var more = items.Count > pageSize;

        if (more)
        {
            items.RemoveAt(pageSize);
        }

        var end = skip + items.Count;
        int total;

        if (items.Count == 0 || (more && end >= known.Value))
        {
            total = await query.CountAsync(cancellationToken);
        }
        else if (more)
        {
            total = known.Value;
        }
        else
        {
            total = end;
        }

        return Page(items, pageIndex, pageSize, total);
    }

    static DataPage<TRow> Page<TRow>(List<TRow> items, int pageIndex, int pageSize, int total)
    {
        return new DataPage<TRow>
        {
            Items = items,
            PageIndex = pageIndex,
            PageSize = pageSize,
            TotalCount = total
        };
    }
}
