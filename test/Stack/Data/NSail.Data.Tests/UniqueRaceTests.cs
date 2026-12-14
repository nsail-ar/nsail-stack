// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using NSail.Messaging;
using NSail.Problems;
using Npgsql;

namespace NSail.Data.Tests;

/// <summary>Two writers of one natural key at once: the unique index refuses the loser, and the
/// pipeline answers it as the 409 <c>AlreadyExists</c> a handler's own check would have thrown.</summary>
public sealed class UniqueRaceTests : IAsyncLifetime
{
    static readonly Guid Lumina = Guid.Parse("11111111-0000-0000-0000-000000000001");

    readonly string _database = "nsail5620_" + Guid.NewGuid().ToString("N")[..12];

    DbContextOptions<ConstraintDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        await Execute("postgres", $"CREATE DATABASE \"{_database}\"");

        _options = new DbContextOptionsBuilder<ConstraintDbContext>()
            .UseNpgsql(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={_database}"))
            .Options;

        await using var db = new ConstraintDbContext(_options, Lumina);

        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();

        await Execute("postgres", $"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Fact]
    public async Task The_loser_of_a_race_on_a_unique_index_is_answered_AlreadyExists()
    {
        await Race(() => new CParent { Id = Guid.NewGuid(), Code = Guid.NewGuid().ToString("N"), Slug = "race" }, "race");
    }

    [Fact]
    public async Task The_loser_of_a_race_on_an_alternate_key_is_answered_AlreadyExists_with_the_code()
    {
        await Race(() => new CParent { Id = Guid.NewGuid(), Code = "A-1", Slug = Guid.NewGuid().ToString("N") }, "A-1");
    }

    async Task Race(Func<CParent> row, string typed)
    {
        var gate = new Barrier(2);

        async Task<Exception?> Save()
        {
            await using var db = new ConstraintDbContext(_options, Lumina);

            db.Add(row());

            var interceptor = new ConcurrencyInterceptor<RaceMessage, int>();

            try
            {
                await interceptor.Invoke(new RaceMessage(), async (_, token) =>
                {
                    gate.SignalAndWait(TimeSpan.FromSeconds(10));

                    return await db.SaveChangesAsync(token);
                }, CancellationToken.None);

                return null;
            }
            catch (Exception exception)
            {
                return exception;
            }
        }

        var results = await Task.WhenAll(Task.Run(Save), Task.Run(Save));
        var refused = Assert.Single(results, result => result is not null);
        var problem = Assert.IsType<BusinessException>(refused);

        Assert.Equal("AlreadyExists", problem.Code);
        Assert.Equal(409, problem.Status);
        Assert.Equal(typed, problem.ToProblem().Issues[0].Arguments!["value"]);

        await using var check = new ConstraintDbContext(_options, Lumina);

        Assert.Equal(1, await check.Set<CParent>().CountAsync());
    }

    static async Task Execute(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(
            ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={database}"));

        await connection.OpenAsync();

        await using var command = new NpgsqlCommand(sql, connection);

        await command.ExecuteNonQueryAsync();
    }

    sealed record RaceMessage : IMessage<int>;
}
