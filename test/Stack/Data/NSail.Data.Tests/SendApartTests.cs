// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSail.Messaging;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Sending;
using NSail.Problems;

namespace NSail.Data.Tests;

/// <summary>A batch whose items are independent operations, on a real Postgres: each item sent
/// apart writes through a <c>DbContext</c> and a transaction of its own, so it stands or falls
/// alone and leaves nothing tracked behind it in the batch's.</summary>
public sealed class SendApartTests : IAsyncLifetime
{
    readonly string _database = "nsail4971_" + Guid.NewGuid().ToString("N")[..12];

    ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        await Admin($"CREATE DATABASE \"{_database}\"");

        var services = new ServiceCollection();

        services.AddDbContext<ItemDbContext>(options => options
            .UseNpgsql(ConnectionStrings.Complete($"Host=localhost;Username=postgres;Database={_database}")));
        services.AddScoped<DbContext>(provider => provider.GetRequiredService<ItemDbContext>());
        services.AddUnitOfWork();
        services.AddMessaging();
        services.AddSingleton<Probe>();
        services.AddScoped<ISender<ProcessBatch>, InProcessSender<ProcessBatch>>();
        services.AddScoped<ISender<ProcessItem>, InProcessSender<ProcessItem>>();
        services.AddScoped<IHandler<ProcessBatch>, BatchHandler>();
        services.AddScoped<IHandler<ProcessItem>, ItemHandler>();

        _provider = services.BuildServiceProvider();

        await using var scope = _provider.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<ItemDbContext>().Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _provider.DisposeAsync();

        NpgsqlConnection.ClearAllPools();

        await Admin($"DROP DATABASE IF EXISTS \"{_database}\" WITH (FORCE)");
    }

    [Fact]
    public async Task Items_sent_apart_stand_after_the_batch_rolls_back()
    {
        await Assert.ThrowsAsync<BusinessException>(() => Send(new ProcessBatch { Count = 2, FailAfter = true }));

        Assert.Equal(["item 0", "item 1"], await Names());
    }

    [Fact]
    public async Task A_refused_item_undoes_only_its_own_row_and_reaches_nothing_the_batch_saves()
    {
        await Send(new ProcessBatch { Count = 3, RefuseAt = 1 });

        var probe = _provider.GetRequiredService<Probe>();

        Assert.Equal(["batch", "item 0", "item 2"], await Names());
        Assert.All(probe.TrackedByBatch, tracked => Assert.Equal(0, tracked));
    }

    // Counted on the change trackers, not timed: an item's cost grows only with what a context
    // already tracks, and every item starts on a context tracking nothing.
    [Fact]
    public async Task Many_items_sent_apart_one_after_another_each_start_on_an_empty_context()
    {
        await Send(new ProcessBatch { Count = 40 });

        var probe = _provider.GetRequiredService<Probe>();

        Assert.Equal(40, probe.TrackedByItem.Count);
        Assert.All(probe.TrackedByItem, tracked => Assert.Equal(1, tracked));
        Assert.All(probe.TrackedByBatch, tracked => Assert.Equal(0, tracked));
        Assert.Equal(41, (await Names()).Count);
    }

    [Fact]
    public async Task An_item_sent_apart_runs_in_the_callers_tenant()
    {
        AmbientTenant.Enter(Tenant.For("lumina", _database));

        await Send(new ProcessBatch { Count = 1 });

        Assert.Equal(["lumina"], _provider.GetRequiredService<Probe>().Tenants);
    }

    async Task Send(ProcessBatch batch)
    {
        await using var scope = _provider.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<Mediator>().Send(batch);
    }

    async Task<List<string>> Names()
    {
        await using var scope = _provider.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<ItemDbContext>().Items
            .Select(item => item.Name)
            .OrderBy(name => name)
            .ToListAsync();
    }

    static async Task Admin(string statement)
    {
        await using var admin = new NpgsqlConnection(ConnectionStrings.Complete("Host=localhost;Username=postgres;Database=postgres;Pooling=false"));

        await admin.OpenAsync();

        await using var command = new NpgsqlCommand(statement, admin);

        await command.ExecuteNonQueryAsync();
    }

    sealed record ProcessBatch : IMessage
    {
        public int Count { get; init; }

        public int RefuseAt { get; init; } = -1;

        public bool FailAfter { get; init; }
    }

    sealed record ProcessItem : IMessage
    {
        public required string Name { get; init; }

        public bool Refuse { get; init; }
    }

    sealed class Probe
    {
        public List<int> TrackedByBatch { get; } = [];

        public List<int> TrackedByItem { get; } = [];

        public List<string?> Tenants { get; } = [];
    }

    sealed class BatchHandler : IHandler<ProcessBatch>
    {
        readonly Mediator _mediator;
        readonly ItemDbContext _db;
        readonly Probe _probe;

        public BatchHandler(Mediator mediator, ItemDbContext db, Probe probe)
        {
            _mediator = mediator;
            _db = db;
            _probe = probe;
        }

        public async Task Handle(ProcessBatch message, CancellationToken cancellationToken = default)
        {
            for (var index = 0; index < message.Count; index++)
            {
                try
                {
                    await _mediator.SendApart(new ProcessItem { Name = "item " + index, Refuse = index == message.RefuseAt }, cancellationToken);
                }
                catch (BusinessException)
                {
                }

                _probe.TrackedByBatch.Add(_db.ChangeTracker.Entries().Count());
            }

            _db.Items.Add(new Item { Id = Guid.NewGuid(), Name = "batch" });

            await _db.SaveChangesAsync(cancellationToken);

            if (message.FailAfter)
                throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The batch says no after its items committed."));
        }
    }

    sealed class ItemHandler : IHandler<ProcessItem>
    {
        readonly ItemDbContext _db;
        readonly Probe _probe;

        public ItemHandler(ItemDbContext db, Probe probe)
        {
            _db = db;
            _probe = probe;
        }

        public async Task Handle(ProcessItem message, CancellationToken cancellationToken = default)
        {
            _db.Items.Add(new Item { Id = Guid.NewGuid(), Name = message.Name });

            await _db.SaveChangesAsync(cancellationToken);

            _probe.TrackedByItem.Add(_db.ChangeTracker.Entries().Count());
            _probe.Tenants.Add(AmbientTenant.Current.Slug);

            if (message.Refuse)
                throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The item says no after it saved."));
        }
    }

    sealed class Item
    {
        public Guid Id { get; set; }

        public string Name { get; set; } = "";
    }

    sealed class ItemDbContext(DbContextOptions<ItemDbContext> options) : DbContext(options)
    {
        public DbSet<Item> Items
        {
            get { return Set<Item>(); }
        }
    }
}
