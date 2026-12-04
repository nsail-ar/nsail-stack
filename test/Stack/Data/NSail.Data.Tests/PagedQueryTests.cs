// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSail.Paging;

namespace NSail.Data.Tests;

// The seam pages without counting what the client already knows: a page past the first, with a
// total in hand, is one query; the first page, a read with no total, an empty page and a row past
// the total all count, and a page that ends the list is its own total.
public sealed class PagedQueryTests : IDisposable
{
    readonly SqliteConnection _connection = new("DataSource=:memory:");
    readonly CountingInterceptor _commands = new();
    readonly PagedDbContext _db;

    public PagedQueryTests()
    {
        _connection.Open();

        _db = new PagedDbContext(new DbContextOptionsBuilder<PagedDbContext>()
            .UseSqlite(_connection)
            .AddInterceptors(_commands)
            .Options);

        _db.Database.EnsureCreated();
        _db.Items.AddRange(Enumerable.Range(1, 25).Select(i => new Item { Id = i, Name = $"item{i:00}" }));
        _db.SaveChanges();
        _commands.Reset();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    [Fact]
    public async Task TheFirstPageCountsAndReadsItsRows()
    {
        var page = await Page(new Ask { PageIndex = 0, PageSize = 10, KnownTotal = 25 });

        Assert.Equal(2, _commands.Count);
        Assert.Equal(25, page.TotalCount);
        Assert.Equal(10, page.Items.Count);
    }

    [Fact]
    public async Task APageWithAKnownTotalIsOneQuery()
    {
        var page = await Page(new Ask { PageIndex = 1, PageSize = 10, KnownTotal = 25 });

        Assert.Equal(1, _commands.Count);
        Assert.Equal(25, page.TotalCount);
        Assert.Equal("item11", page.Items[0]);
    }

    [Fact]
    public async Task APageWithNoTotalCounts()
    {
        var page = await Page(new Ask { PageIndex = 1, PageSize = 10 });

        Assert.Equal(2, _commands.Count);
        Assert.Equal(25, page.TotalCount);
    }

    [Fact]
    public async Task AnEmptyLaterPageRecountsInsteadOfTrustingAStaleTotal()
    {
        var page = await Page(new Ask { PageIndex = 5, PageSize = 10, KnownTotal = 90 });

        Assert.Empty(page.Items);
        Assert.Equal(25, page.TotalCount);
        Assert.Equal(2, _commands.Count);
    }

    [Fact]
    public async Task APageThatReachesAStaleTotalWithRowsPastItRecounts()
    {
        var page = await Page(new Ask { PageIndex = 1, PageSize = 10, KnownTotal = 20 });

        Assert.Equal(2, _commands.Count);
        Assert.Equal(25, page.TotalCount);
        Assert.Equal(10, page.Items.Count);
    }

    [Fact]
    public async Task APageThatPassesAStaleTotalRecounts()
    {
        var page = await Page(new Ask { PageIndex = 1, PageSize = 10, KnownTotal = 15 });

        Assert.Equal(2, _commands.Count);
        Assert.Equal(25, page.TotalCount);
    }

    [Theory]
    [InlineData(2, 10, 15)]
    [InlineData(2, 10, 40)]
    [InlineData(4, 5, 25)]
    public async Task APageThatEndsTheListIsItsOwnTotalInOneQuery(int pageIndex, int pageSize, int knownTotal)
    {
        var page = await Page(new Ask { PageIndex = pageIndex, PageSize = pageSize, KnownTotal = knownTotal });

        Assert.Equal(1, _commands.Count);
        Assert.Equal(25, page.TotalCount);
        Assert.Equal("item25", page.Items[^1]);
    }

    Task<DataPage<string>> Page(Ask ask)
    {
        return _db.Items.OrderBy(i => i.Name).ToDataPageAsync(ask, q => q.Select(i => i.Name));
    }

    sealed class Ask : PagedMessage;

    sealed class Item
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";
    }

    sealed class PagedDbContext(DbContextOptions<PagedDbContext> options) : DbContext(options)
    {
        public DbSet<Item> Items => Set<Item>();
    }

    sealed class CountingInterceptor : DbCommandInterceptor
    {
        public int Count { get; private set; }

        public void Reset()
        {
            Count = 0;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Count++;

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
