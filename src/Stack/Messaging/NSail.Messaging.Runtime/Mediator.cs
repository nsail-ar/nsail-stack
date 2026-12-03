// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using NSail.BclExtensions;
using NSail.Messaging.Runtime.Pipelines;
using NSail.Messaging.Runtime.Publishing;
using NSail.Messaging.Runtime.UnitOfWork;

namespace NSail.Messaging.Runtime;

public class Mediator
{
    static readonly ConcurrentDictionary<(Type Message, Type Result), Type> ResultPipelines = new();
    static readonly ConcurrentDictionary<Type, Type> SendPipelines = new();
    static readonly ConcurrentDictionary<Type, Type> PublishPipelines = new();

    readonly IServiceProvider _serviceProvider;

    public Mediator(IServiceProvider serviceProvider)
    {
        _serviceProvider = serviceProvider
            ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    /// <summary>Request/response: routes the message to its single sender (transport or in-process).</summary>
    public Task<TResult> Send<TResult>(IMessage<TResult> message, CancellationToken cancellationToken = default)
    {
        return Send(message, null, cancellationToken);
    }

    /// <summary>Send carrying headers for this call alone — the correlation id pattern. The
    /// headers are the delivery's, not the caller's: they reach every interceptor, rule and
    /// handler of THIS operation through an injected MessageContextAccessor and end with it.
    /// There is no ambient to write them into on purpose, so a header can never be attached to
    /// an operation by the order two calls happened to be made in.</summary>
    public virtual Task<TResult> Send<TResult>(
        IMessage<TResult> message, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var pipelineType = ResultPipelines.GetOrAdd(
            (message.GetType(), typeof(TResult)), key => typeof(SendPipeline<,>).MakeGenericType(key.Message, key.Result));
        var pipeline = (IPipeline<TResult>)_serviceProvider.GetRequiredService(pipelineType);

        return pipeline.Execute(message, headers, cancellationToken);
    }

    /// <summary>Fire a command: routes the message to its single sender (transport or in-process).</summary>
    public Task Send(IMessage message, CancellationToken cancellationToken = default)
    {
        return Send(message, null, cancellationToken);
    }

    /// <summary>Send carrying headers for this call alone (see the result arity).</summary>
    public virtual Task Send(IMessage message, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var pipelineType = SendPipelines.GetOrAdd(message.GetType(), type => typeof(SendPipeline<>).MakeGenericType(type));
        var pipeline = (IPipeline)_serviceProvider.GetRequiredService(pipelineType);

        return pipeline.Execute(message, headers, cancellationToken);
    }

    /// <summary>Send as an operation of its own, even from inside another: its own scope,
    /// <c>DbContext</c> and transaction, committed when it returns, standing whatever the
    /// calling operation does afterwards. Only for a batch whose items are independent
    /// operations — never for steps that must stand or fall together, which a plain
    /// <c>Send</c> already joins (messaging.md, the ambient unit of work). The caller's
    /// session and tenant still reach it, and the gate judges it as it judges a nested send.</summary>
    public Task<TResult> SendApart<TResult>(IMessage<TResult> message, CancellationToken cancellationToken = default)
    {
        return SendApart(message, null, cancellationToken);
    }

    /// <summary>SendApart carrying headers for this call alone (see Send's own).</summary>
    public Task<TResult> SendApart<TResult>(
        IMessage<TResult> message, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken = default)
    {
        return AmbientUnitOfWork.Apart(() => Send(message, headers, cancellationToken));
    }

    /// <summary>SendApart for a command (see the result arity).</summary>
    public Task SendApart(IMessage message, CancellationToken cancellationToken = default)
    {
        return SendApart(message, null, cancellationToken);
    }

    /// <summary>SendApart carrying headers for this call alone (see the result arity).</summary>
    public Task SendApart(IMessage message, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken = default)
    {
        return AmbientUnitOfWork.Apart(() => Send(message, headers, cancellationToken));
    }

    /// <summary>Broadcast: delivers the message to every handler and subscription; zero listeners is valid.</summary>
    public Task Publish(IMessage message, CancellationToken cancellationToken = default)
    {
        return Publish(message, null, cancellationToken);
    }

    /// <summary>Publish carrying headers for this call alone (see Send's own). Every listener
    /// still hears the event — a header says who asked for it, never who may hear it.</summary>
    public virtual Task Publish(IMessage message, IReadOnlyDictionary<string, string>? headers, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        var pipelineType = PublishPipelines.GetOrAdd(message.GetType(), type => typeof(PublishPipeline<>).MakeGenericType(type));
        var pipeline = (IPipeline)_serviceProvider.GetRequiredService(pipelineType);

        return pipeline.Execute(message, headers, cancellationToken);
    }

    /// <summary>Listens for published messages until the returned IDisposable is disposed.</summary>
    public virtual IDisposable Subscribe<TMessage>(SubscriptionDelegate<TMessage> callback)
        where TMessage : IMessage
    {
        ArgumentNullException.ThrowIfNull(callback);

        var subscriptions = _serviceProvider.GetRequiredService<Subscriptions<TMessage>>();
        subscriptions.Add(callback);

        return new DelegateDisposable(() =>
        {
            subscriptions.Remove(callback);
        });
    }
}