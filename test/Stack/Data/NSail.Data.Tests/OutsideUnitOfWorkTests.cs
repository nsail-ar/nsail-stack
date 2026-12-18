// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using NSail.Messaging;
using NSail.Messaging.Annotations;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Sending;
using NSail.Problems;

namespace NSail.Data.Tests;

/// <summary>A handler that waits on another system, on a real Postgres: marked
/// <see cref="OutsideUnitOfWorkAttribute"/>, it waits with no session of its own "idle in
/// transaction", and each send it makes between waits commits on a connection of its own.</summary>
public sealed class OutsideUnitOfWorkTests : IAsyncLifetime
{
    readonly string _database = "nsail5992_" + Guid.NewGuid().ToString("N")[..12];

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
        services.AddSingleton<Vendor>();
        services.AddScoped<ISender<AskOutside>, InProcessSender<AskOutside>>();
        services.AddScoped<ISender<AskInside>, InProcessSender<AskInside>>();
        services.AddScoped<ISender<RecordTurn>, InProcessSender<RecordTurn>>();
        services.AddScoped<IHandler<AskOutside>, AskOutsideHandler>();
        services.AddScoped<IHandler<AskInside>, AskInsideHandler>();
        services.AddScoped<IHandler<RecordTurn>, RecordTurnHandler>();
        services.AddScoped<ISender<SaveOutside>, InProcessSender<SaveOutside>>();
        services.AddScoped<IHandler<SaveOutside>, SaveOutsideHandler>();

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
    public async Task An_outside_handler_waits_with_no_session_idle_in_transaction()
    {
        var vendor = _provider.GetRequiredService<Vendor>();

        var asking = Send(new AskOutside());

        await vendor.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var idle = await IdleInTransaction();

        vendor.Answer.SetResult();
        await asking;

        Assert.Equal(0, idle);
        Assert.Equal([false], vendor.InTransaction);
        Assert.Equal(["turn 1"], await Names());
    }

    // The probe itself, read where it must see one: the same wait under a plain send holds the
    // operation's transaction open across it.
    [Fact]
    public async Task A_plain_handler_waits_holding_its_transaction()
    {
        var vendor = _provider.GetRequiredService<Vendor>();

        var asking = Send(new AskInside());

        await vendor.Waiting.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var idle = await IdleInTransaction();

        vendor.Answer.SetResult();
        await asking;

        Assert.Equal(1, idle);
        Assert.Equal([true], vendor.InTransaction);
    }

    [Fact]
    public async Task A_turn_an_outside_handler_recorded_stands_when_the_handler_fails_after_it()
    {
        var vendor = _provider.GetRequiredService<Vendor>();

        vendor.Answer.SetResult();

        await Assert.ThrowsAsync<BusinessException>(() => Send(new AskOutside { FailAfter = true }));

        Assert.Equal(["turn 1"], await Names());
    }

    [Fact]
    public async Task A_turn_an_outside_handler_records_runs_in_the_callers_tenant()
    {
        var vendor = _provider.GetRequiredService<Vendor>();

        vendor.Answer.SetResult();

        AmbientTenant.Enter(Tenant.For("lumina", _database));

        await Send(new AskOutside());

        Assert.Equal(["lumina"], vendor.Tenants);
    }

    // Its own save is a commit, and a transaction it opens on its injected context groups the
    // writes that fall together: one that fails takes its writes with it and nothing before it.
    [Fact]
    public async Task An_outside_handlers_save_stands_and_a_transaction_it_opens_falls_whole()
    {
        await Assert.ThrowsAsync<BusinessException>(() => Send(new SaveOutside()));

        Assert.Equal(["alone"], await Names());
    }

    async Task Send(IMessage message)
    {
        await using var scope = _provider.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<Mediator>().Send(message);
    }

    async Task<List<string>> Names()
    {
        await using var scope = _provider.CreateAsyncScope();

        return await scope.ServiceProvider.GetRequiredService<ItemDbContext>().Items
            .Select(item => item.Name)
            .OrderBy(name => name)
            .ToListAsync();
    }

    async Task<long> IdleInTransaction()
    {
        await using var admin = new NpgsqlConnection(ConnectionStrings.Complete("Host=localhost;Username=postgres;Database=postgres;Pooling=false"));

        await admin.OpenAsync();

        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = @database AND state = 'idle in transaction'", admin);

        command.Parameters.AddWithValue("database", _database);

        return (long)(await command.ExecuteScalarAsync())!;
    }

    static async Task Admin(string statement)
    {
        await using var admin = new NpgsqlConnection(ConnectionStrings.Complete("Host=localhost;Username=postgres;Database=postgres;Pooling=false"));

        await admin.OpenAsync();

        await using var command = new NpgsqlCommand(statement, admin);

        await command.ExecuteNonQueryAsync();
    }

    [OutsideUnitOfWork]
    sealed record AskOutside : IMessage
    {
        public bool FailAfter { get; init; }
    }

    sealed record AskInside : IMessage;

    [OutsideUnitOfWork]
    sealed record SaveOutside : IMessage;

    sealed record RecordTurn : IMessage
    {
        public required string Name { get; init; }
    }

    // The other system: it says when the question is waiting on it and answers when told.
    sealed class Vendor
    {
        public TaskCompletionSource Waiting { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public List<bool> InTransaction { get; } = [];

        public List<string?> Tenants { get; } = [];
    }

    // Reads the application, waits on the vendor, then records the turn: the shape of a
    // question answered over turns.
    abstract class Asking
    {
        readonly Mediator _mediator;
        readonly ItemDbContext _db;
        readonly Vendor _vendor;

        protected Asking(Mediator mediator, ItemDbContext db, Vendor vendor)
        {
            _mediator = mediator;
            _db = db;
            _vendor = vendor;
        }

        protected async Task Ask(bool failAfter, CancellationToken cancellationToken)
        {
            await _db.Items.CountAsync(cancellationToken);

            _vendor.InTransaction.Add(_db.Database.CurrentTransaction is not null);
            _vendor.Waiting.SetResult();

            await _vendor.Answer.Task.WaitAsync(cancellationToken);

            await _mediator.Send(new RecordTurn { Name = "turn 1" }, cancellationToken);

            if (failAfter)
                throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The question fails after its turn was recorded."));
        }
    }

    sealed class AskOutsideHandler(Mediator mediator, ItemDbContext db, Vendor vendor)
        : Asking(mediator, db, vendor), IHandler<AskOutside>
    {
        public Task Handle(AskOutside message, CancellationToken cancellationToken = default)
        {
            return Ask(message.FailAfter, cancellationToken);
        }
    }

    sealed class AskInsideHandler(Mediator mediator, ItemDbContext db, Vendor vendor)
        : Asking(mediator, db, vendor), IHandler<AskInside>
    {
        public Task Handle(AskInside message, CancellationToken cancellationToken = default)
        {
            return Ask(false, cancellationToken);
        }
    }

    sealed class RecordTurnHandler : IHandler<RecordTurn>
    {
        readonly ItemDbContext _db;
        readonly Vendor _vendor;

        public RecordTurnHandler(ItemDbContext db, Vendor vendor)
        {
            _db = db;
            _vendor = vendor;
        }

        public async Task Handle(RecordTurn message, CancellationToken cancellationToken = default)
        {
            _db.Items.Add(new Item { Id = Guid.NewGuid(), Name = message.Name });

            await _db.SaveChangesAsync(cancellationToken);

            _vendor.Tenants.Add(AmbientTenant.Current.Slug);
        }
    }

    sealed class SaveOutsideHandler : IHandler<SaveOutside>
    {
        readonly ItemDbContext _db;

        public SaveOutsideHandler(ItemDbContext db)
        {
            _db = db;
        }

        public async Task Handle(SaveOutside message, CancellationToken cancellationToken = default)
        {
            _db.Items.Add(new Item { Id = Guid.NewGuid(), Name = "alone" });
            await _db.SaveChangesAsync(cancellationToken);

            await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

            _db.Items.Add(new Item { Id = Guid.NewGuid(), Name = "together 1" });
            await _db.SaveChangesAsync(cancellationToken);

            _db.Items.Add(new Item { Id = Guid.NewGuid(), Name = "together 2" });
            await _db.SaveChangesAsync(cancellationToken);

            throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The pair fails before it commits."));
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
