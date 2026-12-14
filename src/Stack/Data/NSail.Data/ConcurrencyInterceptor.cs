// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using NSail.Messaging;
using NSail.Messaging.Runtime.Pipelines;
using NSail.Problems;

namespace NSail.Data;

/// <summary>Turns a lost optimistic-concurrency race into the standard conflict Problem, and a
/// lost race on a unique index into <c>AlreadyExists</c>, for every send a host with a DbContext
/// serves. It sits in the pipeline rather than at the HTTP
/// edge because an in-process caller — a Blazor screen composed into the same host — never
/// passes through that edge and would otherwise meet the raw provider exception.</summary>
public sealed class ConcurrencyInterceptor<TMessage> : IInterceptor<TMessage>
    where TMessage : IMessage
{
    public async Task Invoke(TMessage message, PipelineDelegate<TMessage> next, CancellationToken cancellationToken)
    {
        try
        {
            await next(message, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new BusinessException(await Concurrency.Describe(exception, cancellationToken).ConfigureAwait(false));
        }
        catch (DbUpdateException exception) when (ConcurrentNumbering.IsUniqueViolation(exception) && Concurrency.IsNaturalKey(exception))
        {
            throw new BusinessException(Concurrency.DescribeDuplicate(exception));
        }
    }
}

public sealed class ConcurrencyInterceptor<TMessage, TResult> : IInterceptor<TMessage, TResult>
    where TMessage : IMessage<TResult>
{
    public async Task<TResult> Invoke(TMessage message, PipelineDelegate<TMessage, TResult> next, CancellationToken cancellationToken)
    {
        try
        {
            return await next(message, cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException exception)
        {
            throw new BusinessException(await Concurrency.Describe(exception, cancellationToken).ConfigureAwait(false));
        }
        catch (DbUpdateException exception) when (ConcurrentNumbering.IsUniqueViolation(exception) && Concurrency.IsNaturalKey(exception))
        {
            throw new BusinessException(Concurrency.DescribeDuplicate(exception));
        }
    }
}
