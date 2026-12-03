// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using NSail.Messaging;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Sending;

namespace NSail.Security.Tests;

/// <summary>A batch handler that sends each item apart from a scope of its own, with the
/// session it put on that scope: the item opens yet another scope, and still runs as that
/// session.</summary>
public sealed class SendApartSessionTests
{
    static readonly Session Importer = new()
    {
        IsAuthenticated = true,
        UserId = Guid.NewGuid(),
        PartyId = Guid.NewGuid(),
    };

    [Fact]
    public async Task A_send_apart_runs_as_the_session_its_caller_put_on_its_scope()
    {
        var services = new ServiceCollection();

        services.AddMessaging();
        services.AddScoped<SessionProvider>();
        services.AddSingleton<SeenItem>();
        services.AddScoped<ISender<RunBatch>, InProcessSender<RunBatch>>();
        services.AddScoped<ISender<RunItem>, InProcessSender<RunItem>>();
        services.AddScoped<IHandler<RunBatch>, BatchHandler>();
        services.AddScoped<IHandler<RunItem>, ItemHandler>();

        await using var provider = services.BuildServiceProvider();

        await using (var scope = provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new RunBatch());
        }

        var seen = provider.GetRequiredService<SeenItem>();

        Assert.NotNull(seen.Session);
        Assert.Equal(Importer.UserId, seen.Session.UserId);
        Assert.Equal(Importer.PartyId, seen.Session.PartyId);
    }

    sealed record RunBatch : IMessage;

    sealed record RunItem : IMessage;

    sealed class SeenItem
    {
        public Session? Session;
    }

    sealed class BatchHandler : IHandler<RunBatch>
    {
        readonly IServiceScopeFactory _scopes;

        public BatchHandler(IServiceScopeFactory scopes)
        {
            _scopes = scopes;
        }

        public async Task Handle(RunBatch message, CancellationToken cancellationToken = default)
        {
            await using var scope = _scopes.CreateAsyncScope();

            scope.ServiceProvider.GetRequiredService<SessionProvider>().Session = Importer;

            await scope.ServiceProvider.GetRequiredService<Mediator>().SendApart(new RunItem(), cancellationToken);
        }
    }

    sealed class ItemHandler : IHandler<RunItem>
    {
        readonly SessionProvider _sessions;
        readonly SeenItem _seen;

        public ItemHandler(SessionProvider sessions, SeenItem seen)
        {
            _sessions = sessions;
            _seen = seen;
        }

        public Task Handle(RunItem message, CancellationToken cancellationToken = default)
        {
            _seen.Session = _sessions.Session;

            return Task.CompletedTask;
        }
    }
}
