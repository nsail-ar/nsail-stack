// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using NSail.Problems;

namespace NSail.Messaging.Runtime.UnitOfWork;

// The outermost in-process send owns the scope and the transaction; every send nested inside it
// joins both. Before this, each nested Mediator.Send took a scope — and therefore a DbContext and
// a connection — of its own and committed alone, so a composing handler whose step 2 failed left
// step 1 standing: a stock movement with no sale behind it, a delivered order whose delivery was
// refused, a credit note for a return that never happened.
//
// The ambient travels by AsyncLocal because that is the only channel a handler cannot forget to
// pass: composing handlers send exactly as they did, and the cure lives once, here.
//
// It is deliberately not reachable from a handler: there is no ambient to inspect (CommitWatch,
// the span's own view of the COMMIT, is internal). A handler may
// say two things about it. AfterCommit — work that must not race the rows this operation has not
// committed yet, run strictly after the commit and never at all after a rollback. And
// Mediator.SendApart — a send that is an operation of its own, for a batch whose items are
// independent operations: it starts with no ambient on its flow, so it opens a scope and a
// transaction of its own and commits where it returns. Everything else on the flow (session,
// tenant, grant) still reaches it. A message may say one thing: [OutsideUnitOfWork], which runs
// its outermost send the way Outside below does.
static class AmbientUnitOfWork
{
    static readonly AsyncLocal<Unit?> Current = new();

    // How far inside the ambient this async flow is. Two sends started in parallel from one
    // handler read the same value and so collide on the same key — which is how the guard below
    // tells concurrency apart from nesting, a distinction a plain counter cannot make.
    static readonly AsyncLocal<int> Depth = new();

    public static Task Run(
        IServiceScopeFactory scopeFactory,
        string messageType,
        Func<IServiceProvider, CancellationToken, Task> handle,
        CancellationToken cancellationToken)
    {
        return Run<object?>(
            scopeFactory,
            messageType,
            async (services, token) =>
            {
                await handle(services, token).ConfigureAwait(false);
                return null;
            },
            cancellationToken);
    }

    public static async Task<TResult> Run<TResult>(
        IServiceScopeFactory scopeFactory,
        string messageType,
        Func<IServiceProvider, CancellationToken, Task<TResult>> handle,
        CancellationToken cancellationToken)
    {
        if (Current.Value is { } ambient)
        {
            return await Join(ambient, messageType, handle, cancellationToken).ConfigureAwait(false);
        }

        // A store's transient failure while the unit begins (a session a restart ended, a refused
        // open) runs the operation again on a fresh scope: nothing of the caller's has run yet.
        // Once the handler has started it may have called another system, which no rollback
        // undoes, so a failure from there on reaches the caller — and so does a failed commit,
        // whose outcome is in doubt.
        for (var attempt = 1; ; attempt++)
        {
            await using var scope = scopeFactory.CreateAsyncScope();

            var unit = new Unit(scope.ServiceProvider);
            var started = false;
            TResult result;

            try
            {
                // Opened here rather than at the first write, because the runtime has no honest
                // signal for "the first write": the candidates are an EF interceptor every host
                // would have to remember to wire (and would lose atomicity by forgetting) and a
                // guess from the message's shape (which a command that returns a result would
                // silently fall outside of). A read-only send pays one BEGIN and one COMMIT on a
                // connection it was going to open anyway — the accepted cost of the ratified design.
                await unit.Begin(cancellationToken).ConfigureAwait(false);

                scope.ServiceProvider.GetRequiredService<AfterCommit>().Open();

                started = true;

                result = await Invoke(unit, 1, () => handle(scope.ServiceProvider, cancellationToken))
                    .ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                await unit.Rollback().ConfigureAwait(false);

                if (started || cancellationToken.IsCancellationRequested || unit.RetryAfter(failure, attempt) is not { } wait)
                {
                    throw;
                }

                await Task.Delay(wait, cancellationToken).ConfigureAwait(false);

                continue;
            }

            try
            {
                // Untokened: once the handler has returned, its operation commits whatever the
                // caller's token says — a caller that left after the work was done cancels
                // nothing, and a COMMIT cancelled in flight would leave its outcome in doubt.
                await unit.Commit().ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                await unit.Rollback().ConfigureAwait(false);
                unit.Settle(failure);
                throw;
            }

            unit.Settle(null);

            // Outside the try, where nothing it does can reach Rollback: the stores have
            // committed, so a failure past this point is a failure of work registered ABOUT a
            // commit that stood, and undoing is no longer on the table. AfterCommit reports its own.
            await scope.ServiceProvider.GetRequiredService<AfterCommit>().Drain().ConfigureAwait(false);

            return result;
        }
    }

    // A send of an [OutsideUnitOfWork] message that no operation is carrying: a scope with no
    // unit begun, so its DbContext opens a connection per command and gives it back, and a
    // handler flow with no ambient, so each send it makes opens, and commits, an operation of its
    // own. Nothing to retry: no store began. Its AfterCommit has no commit to wait on, so the
    // handler's return stands in for one.
    public static Task Outside(
        IServiceScopeFactory scopeFactory,
        string messageType,
        Func<IServiceProvider, CancellationToken, Task> handle,
        CancellationToken cancellationToken)
    {
        return Outside<object?>(
            scopeFactory,
            messageType,
            async (services, token) =>
            {
                await handle(services, token).ConfigureAwait(false);
                return null;
            },
            cancellationToken);
    }

    public static async Task<TResult> Outside<TResult>(
        IServiceScopeFactory scopeFactory,
        string messageType,
        Func<IServiceProvider, CancellationToken, Task<TResult>> handle,
        CancellationToken cancellationToken)
    {
        if (Current.Value is { } ambient)
        {
            return await Join(ambient, messageType, handle, cancellationToken).ConfigureAwait(false);
        }

        await using var scope = scopeFactory.CreateAsyncScope();

        var afterCommit = scope.ServiceProvider.GetRequiredService<AfterCommit>();

        afterCommit.Open();

        var result = await Invoke(null, 0, () => handle(scope.ServiceProvider, cancellationToken)).ConfigureAwait(false);

        await afterCommit.Drain().ConfigureAwait(false);

        return result;
    }

    internal static bool TryWatchCommit(Action<Exception?> settle)
    {
        if (Current.Value is { } unit && Depth.Value == 1)
        {
            return unit.TryWatch(settle);
        }

        return false;
    }

    public static TTask Apart<TTask>(Func<TTask> start)
        where TTask : Task
    {
        return Invoke(null, 0, start);
    }

    static async Task<TResult> Join<TResult>(
        Unit ambient,
        string messageType,
        Func<IServiceProvider, CancellationToken, Task<TResult>> handle,
        CancellationToken cancellationToken)
    {
        var depth = Depth.Value;

        ambient.Enter(depth, messageType);

        try
        {
            return await Invoke(ambient, depth + 1, () => handle(ambient.Services, cancellationToken))
                .ConfigureAwait(false);
        }
        finally
        {
            ambient.Leave(depth);
        }
    }

    // The ambient is written, the handler is STARTED, and the write is undone before this method
    // ever awaits. An AsyncLocal written inside an async method reaches the handler's own flow (it
    // is captured at the handler's first await) but also leaks back to the caller for as long as
    // the caller has not awaited — and a caller that starts two sends before awaiting either is
    // exactly the case the depth key exists to catch. Undoing the write at once is what keeps the
    // second send reading the depth it was really started at.
    static TTask Invoke<TTask>(Unit? unit, int depth, Func<TTask> start)
        where TTask : Task
    {
        var previousUnit = Current.Value;
        var previousDepth = Depth.Value;

        Current.Value = unit;
        Depth.Value = depth;

        try
        {
            return start();
        }
        finally
        {
            Current.Value = previousUnit;
            Depth.Value = previousDepth;
        }
    }

    sealed class Unit
    {
        readonly IUnitOfWork[] _stores;
        readonly HashSet<int> _active = [];
        readonly object _gate = new();
        Action<Exception?>? _watcher;

        public Unit(IServiceProvider services)
        {
            Services = services;
            _stores = services.GetServices<IUnitOfWork>().ToArray();
        }

        public IServiceProvider Services { get; }

        public bool TryWatch(Action<Exception?> settle)
        {
            lock (_gate)
            {
                if (_watcher is not null)
                {
                    return false;
                }

                _watcher = settle;

                return true;
            }
        }

        public void Settle(Exception? commitFailure)
        {
            Action<Exception?>? watcher;

            lock (_gate)
            {
                watcher = _watcher;
                _watcher = null;
            }

            watcher?.Invoke(commitFailure);
        }

        // One scope means one DbContext and one connection, and neither survives two operations
        // at once. Sends run one after another inside a handler, so a second one arriving at the
        // same depth means the flow forked — refused by name here rather than left to surface as
        // a torn transaction or as EF's own complaint about a context already in use.
        public void Enter(int depth, string messageType)
        {
            lock (_gate)
            {
                if (!_active.Add(depth))
                {
                    throw new BusinessException(MessagingProblem.ConcurrentSend(messageType));
                }
            }
        }

        public void Leave(int depth)
        {
            lock (_gate)
            {
                _active.Remove(depth);
            }
        }

        public async Task Begin(CancellationToken cancellationToken)
        {
            foreach (var store in _stores)
            {
                await store.Begin(cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task Commit()
        {
            foreach (var store in _stores)
            {
                await store.Commit().ConfigureAwait(false);
            }
        }

        public async Task Rollback()
        {
            foreach (var store in _stores)
            {
                try
                {
                    await store.Rollback().ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The failure that brought the flow here is the one the caller has to read. A
                    // store whose undo also fails has lost its connection, which undoes the work
                    // anyway; rethrowing would replace the cause with its consequence.
                }
            }
        }

        public TimeSpan? RetryAfter(Exception failure, int attempt)
        {
            foreach (var store in _stores)
            {
                if (store.RetryAfter(failure, attempt) is { } wait)
                {
                    return wait;
                }
            }

            return null;
        }
    }
}
