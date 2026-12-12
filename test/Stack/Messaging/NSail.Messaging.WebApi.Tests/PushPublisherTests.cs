// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Publishing;
using NSail.Messaging.Runtime.Sending;
using NSail.Messaging.Runtime.UnitOfWork;
using NSail.Messaging.WebApi.Push;

namespace NSail.Messaging.WebApi.Tests;

/// <summary>A pushed event leaves after the operation that published it commits, and never for
/// one that rolled back; outside an operation it leaves at once.</summary>
public sealed class PushPublisherTests
{
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(40);

    sealed record Moved : IMessage;

    sealed record Move : IMessage
    {
        public bool Refuse { get; init; }
    }

    sealed class Book
    {
        public volatile bool Committed;
    }

    sealed class SlowCommit : IUnitOfWork
    {
        readonly Book _book;

        public SlowCommit(Book book)
        {
            _book = book;
        }

        public Task Begin(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        public async Task Commit()
        {
            await Task.Delay(200);

            _book.Committed = true;
        }

        public Task Rollback()
        {
            return Task.CompletedTask;
        }
    }

    sealed class MoveHandler : IHandler<Move>
    {
        readonly IPublisher<Moved> _publisher;

        public MoveHandler(IPublisher<Moved> publisher)
        {
            _publisher = publisher;
        }

        public async Task Handle(Move message, CancellationToken cancellationToken = default)
        {
            await _publisher.Publish(new Moved(), cancellationToken);

            if (message.Refuse)
                throw new InvalidOperationException("Refused after publishing.");
        }
    }

    sealed class Rig : IAsyncDisposable
    {
        readonly List<bool> _seenCommitted = [];
        readonly SemaphoreSlim _arrived = new(0);
        readonly CancellationTokenSource _cancel = new();
        Task _held = Task.CompletedTask;

        public ServiceProvider Services { get; private set; } = null!;

        public Book Book { get; } = new();

        public IReadOnlyList<bool> Seen
        {
            get
            {
                lock (_seenCommitted)
                {
                    return [.. _seenCommitted];
                }
            }
        }

        public static async Task<Rig> Open()
        {
            var rig = new Rig();
            var services = new ServiceCollection();

            services.AddMessaging();
            services.AddLogging();
            services.AddSignalR();
            services.AddSingleton(rig.Book);
            services.AddSingleton<PushStreams>();
            services.AddScoped<PushAudience>();
            services.AddScoped<IUnitOfWork, SlowCommit>();
            services.AddScoped<ISender<Move>, InProcessSender<Move>>();
            services.AddScoped<IHandler<Move>, MoveHandler>();
            services.AddScoped<IPublisher<Moved>, PushPublisher<Moved>>();

            rig.Services = services.BuildServiceProvider();

            var registered = new TaskCompletionSource();

            rig._held = rig.Services.GetRequiredService<PushStreams>().Hold(
                "install",
                (_, _) =>
                {
                    lock (rig._seenCommitted)
                    {
                        rig._seenCommitted.Add(rig.Book.Committed);
                    }

                    rig._arrived.Release();

                    return Task.CompletedTask;
                },
                rig._cancel.Token,
                _ =>
                {
                    registered.SetResult();

                    return Task.CompletedTask;
                });

            await registered.Task.WaitAsync(Patience);

            return rig;
        }

        public Task Arrival()
        {
            return _arrived.WaitAsync(Patience);
        }

        public async ValueTask DisposeAsync()
        {
            _cancel.Cancel();
            await _held.WaitAsync(Patience);
            await Services.DisposeAsync();
        }
    }

    [Fact]
    public async Task A_push_published_inside_an_operation_leaves_after_it_commits()
    {
        await using var rig = await Rig.Open();
        await using var scope = rig.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Move());
        await rig.Arrival();

        Assert.Equal([true], rig.Seen);
    }

    [Fact]
    public async Task A_rolled_back_operation_pushes_nothing()
    {
        await using var rig = await Rig.Open();
        await using var scope = rig.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Move { Refuse = true }));

        await Task.Delay(200);

        Assert.Empty(rig.Seen);
    }

    [Fact]
    public async Task A_push_with_no_operation_leaves_at_once()
    {
        await using var rig = await Rig.Open();
        await using var scope = rig.Services.CreateAsyncScope();

        await scope.ServiceProvider.GetRequiredService<IPublisher<Moved>>().Publish(new Moved(), default);
        await rig.Arrival();

        Assert.Equal([false], rig.Seen);
    }
}
