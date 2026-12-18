// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.DependencyInjection;
using NSail.Messaging.Annotations;
using NSail.Messaging.Runtime.Context;
using NSail.Messaging.Runtime.Pipelines;
using NSail.Messaging.Runtime.Sending;
using NSail.Messaging.Runtime.UnitOfWork;
using NSail.Messaging.Runtime.Validation;
using NSail.Problems;

namespace NSail.Messaging.Runtime.Tests;

// The ambient unit of work, at the altitude where its rules are rules: the outermost in-process
// send owns the scope and the transaction, a nested send joins both, anything escaping the
// outermost undoes everything, and a fork inside one operation is refused by name. The five
// business faces this cures are pinned in NSail.Optical.Scenarios.Tests.
public sealed class AmbientUnitOfWorkTests
{
    [Fact]
    public async Task A_nested_send_runs_in_the_outermost_sends_scope()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Outer());
        }

        Assert.Equal(2, log.Scopes.Count);
        Assert.Single(log.Scopes.Distinct());
    }

    [Fact]
    public async Task Two_operations_do_not_share_a_scope()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<Mediator>();

            await mediator.Send(new Inner());
            await mediator.Send(new Inner());
        }

        Assert.Equal(2, log.Scopes.Distinct().Count());
    }

    [Fact]
    public async Task One_operation_opens_and_commits_exactly_one_unit()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Outer());
        }

        Assert.Equal(["begin", "commit"], log.Steps);
    }

    [Fact]
    public async Task Anything_escaping_the_outermost_send_undoes_the_whole_operation()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<BusinessException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Failing()));
        }

        Assert.Equal(["begin", "rollback"], log.Steps);
    }

    // The caller left after the handler returned: its work is done, and the operation commits.
    [Fact]
    public async Task A_send_whose_caller_left_after_its_handler_returned_commits()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Abandoned(), services.GetRequiredService<Caller>().Token);
        }

        Assert.Equal(["begin", "commit"], log.Steps);
        Assert.Equal(["abandoned"], ledger.Entries);
    }

    // The handler saw the cancellation and stopped, so its work is not done and nothing stands.
    [Fact]
    public async Task A_send_whose_handler_stops_on_the_cancellation_rolls_back()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Abandoned { Stop = true }, services.GetRequiredService<Caller>().Token));
        }

        Assert.Equal(["begin", "rollback"], log.Steps);
        Assert.Empty(ledger.Entries);
    }

    [Fact]
    public async Task Two_sends_started_in_parallel_inside_one_operation_are_refused_by_name()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            var refusal = await Assert.ThrowsAsync<BusinessException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Forking()));

            Assert.Equal("ConcurrentSend", refusal.Code);
            Assert.Equal(nameof(Inner), Assert.Single(refusal.Issues).Source);
        }

        Assert.Equal(["begin", "rollback"], log.Steps);
    }

    [Fact]
    public async Task A_send_on_another_transport_opens_no_unit()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Remote());
        }

        Assert.Empty(log.Steps);
    }

    [Fact]
    public async Task The_outermost_sends_interceptor_is_built_by_the_sends_own_scope()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Watched());
        }

        Assert.Equal(2, log.Scopes.Count);
        Assert.Single(log.Scopes.Distinct());
    }

    [Fact]
    public async Task A_refusal_undoes_the_outermost_interceptors_own_write()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<BusinessException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Watched { Refuse = true }));
        }

        Assert.Empty(ledger.Entries);
        Assert.Equal(["begin", "rollback"], log.Steps);
    }

    [Fact]
    public async Task A_refusal_undoes_the_outermost_interceptors_own_write_when_the_message_carries_a_result()
    {
        var services = Build();

        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<BusinessException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Counted { Refuse = true }));
        }

        Assert.Empty(ledger.Entries);
    }

    [Fact]
    public async Task A_successful_operation_commits_the_interceptors_write_with_the_handlers()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Watched());
        }

        Assert.Equal(["interceptor", "handler"], ledger.Entries);
        Assert.Equal(["begin", "commit"], log.Steps);
    }

    // The generated endpoints' own entry pipeline, resolved per request by [FromServices]. It is
    // the top-level send of every HTTP call a product makes, so the rule above has to hold from
    // here too and not only from Mediator.Send.
    [Fact]
    public async Task A_refusal_undoes_the_interceptors_write_from_the_endpoints_entry_pipeline()
    {
        var services = Build();

        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            var pipeline = scope.ServiceProvider.GetRequiredService<InProcessSendPipeline<Watched>>();

            await Assert.ThrowsAsync<BusinessException>(
                () => pipeline.Execute(new Watched { Refuse = true }, null, CancellationToken.None));
        }

        Assert.Empty(ledger.Entries);
    }

    // A send crossing a process boundary is a second operation by design: no unit opens, and its
    // interceptor is built by the caller's scope because there is no other scope to build it from.
    [Fact]
    public async Task A_transport_sends_interceptor_stays_in_the_callers_scope()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Remote());

            Assert.Equal(scope.ServiceProvider.GetRequiredService<ScopeMarker>().Id, Assert.Single(log.Scopes));
        }

        Assert.Empty(log.Steps);
        Assert.Equal(["interceptor"], ledger.Entries);
    }

    // AfterCommit is the one thing a handler may say about the unit: work that must not race
    // the rows the operation has not committed yet. The order is the whole contract — the
    // invitation a CreateParty defers is read back on a connection of its own, which sees
    // nothing until this commit (nsail#1988).
    [Fact]
    public async Task Work_a_handler_registers_runs_after_the_operation_commits()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Noticing());
        }

        Assert.Equal(["begin", "commit", "after-commit"], log.Steps);
    }

    [Fact]
    public async Task Work_registered_by_an_operation_that_is_undone_never_runs()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<BusinessException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Noticing { Refuse = true }));
        }

        Assert.Equal(["begin", "rollback"], log.Steps);
    }

    // The registration belongs to the OPERATION, not to the handler that made it: a nested
    // send returning is not a commit, and the work waits for the one that is.
    [Fact]
    public async Task A_nested_sends_registration_waits_for_the_outermost_commit()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Composing());
        }

        Assert.Equal(["begin", "after the nested send", "commit", "after-commit"], log.Steps);
    }

    // A commit that stood is not a failure to report: the save answers as a save, and the
    // registration that threw costs neither the commit nor the registration behind it.
    [Fact]
    public async Task A_registration_that_throws_costs_neither_the_commit_nor_the_next_registration()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Noticing { FailFirst = true });
        }

        Assert.Equal(["begin", "commit", "after-commit"], log.Steps);
    }

    // A batch whose items are independent operations: each item sent apart owns its scope and
    // its transaction and stands on its own commit, whatever the batch does afterwards.
    [Fact]
    public async Task A_send_apart_stands_after_the_operation_it_was_sent_from_rolls_back()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<BusinessException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Batch { Item = new Watched(), FailAfter = true }));
        }

        Assert.Equal(["interceptor", "handler"], ledger.Entries);
        Assert.Equal(["begin", "begin", "commit", "after the item", "rollback"], log.Steps);
        Assert.Equal(2, log.Scopes.Distinct().Count());
    }

    [Fact]
    public async Task A_refused_send_apart_undoes_only_its_own_work_and_the_batch_carries_on()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Batch { Item = new Watched { Refuse = true } });
        }

        Assert.Equal(["batch"], ledger.Entries);
        Assert.Equal(["begin", "begin", "rollback", "item refused", "after the item", "commit"], log.Steps);
    }

    // The item's own commit is the one its registration waits for — unlike a nested send's,
    // which waits for the outermost (A_nested_sends_registration_waits_for_the_outermost_commit).
    [Fact]
    public async Task A_send_aparts_registration_runs_after_its_own_commit()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Batch { Item = new Noticing() });
        }

        Assert.Equal(["begin", "begin", "commit", "after-commit", "after the item", "commit"], log.Steps);
    }

    [Fact]
    public async Task A_send_apart_reads_the_headers_it_was_sent_with()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(
                new Batch { Item = new Heard(), Headers = new Dictionary<string, string> { ["Correlation"] = "row-7" } });
        }

        Assert.Contains("heard row-7", log.Steps);
    }

    // Sending an item apart leaves the batch's own ambient where it was: the batch's next plain
    // send, and everything nested in it, joins the batch.
    [Fact]
    public async Task A_plain_send_after_a_send_apart_still_joins_the_batch()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Batch { Item = new Inner(), ThenJoin = true });
        }

        Assert.Equal(4, log.Scopes.Count);
        Assert.Equal(2, log.Scopes.Distinct().Count());
        Assert.Equal(log.Scopes[0], log.Scopes[3]);
    }

    // A message that waits on another system opts out of the unit: it begins nothing, and each
    // send its handler makes is an operation of its own that stands whatever the handler does
    // afterwards.
    [Fact]
    public async Task An_outside_send_begins_no_unit_and_each_send_it_makes_commits_where_it_returns()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<BusinessException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Asking { Tool = new Watched(), FailAfter = true }));
        }

        Assert.Equal(["begin", "commit", "after the tool"], log.Steps);
        Assert.Equal(["asked", "interceptor", "handler"], ledger.Entries);
        Assert.Equal(2, log.Scopes.Distinct().Count());
    }

    [Fact]
    public async Task An_outside_sends_tool_reads_the_headers_it_was_sent_with()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(
                new Asking { Tool = new Heard(), Headers = new Dictionary<string, string> { ["Correlation"] = "turn-2" } });
        }

        Assert.Contains("heard turn-2", log.Steps);
    }

    // No ambient to fork: two tools started at once are two operations, as two sends apart are.
    [Fact]
    public async Task Two_sends_started_in_parallel_from_an_outside_handler_are_two_operations()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Asking { Tool = new Inner(), Parallel = true });
        }

        Assert.Equal(["after the tool", "begin", "begin", "commit", "commit"], log.Steps.Order(StringComparer.Ordinal));
        Assert.Equal(3, log.Scopes.Distinct().Count());
    }

    [Fact]
    public async Task An_outside_send_is_refused_by_its_interceptor_before_its_handler_runs()
    {
        var services = Build();

        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<BusinessException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Asking { Tool = new Inner(), Gate = "refuse" }));
        }

        Assert.Empty(ledger.Entries);
    }

    [Fact]
    public async Task An_outside_send_is_refused_by_its_rules_before_its_handler_runs()
    {
        var services = Build();

        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<Mediator>();

            await Assert.ThrowsAsync<BusinessException>(() => mediator.Send(new Asking { Tool = new Inner(), Rule = "refuse" }));
            await Assert.ThrowsAsync<BusinessException>(() => mediator.Send(new Asking { Tool = new Inner(), Turns = 99 }));
        }

        Assert.Equal(["gate", "gate"], ledger.Entries);
    }

    // With no commit to wait on, the handler's return stands in for one, and a handler that
    // throws drains nothing.
    [Fact]
    public async Task An_outside_handlers_registration_runs_when_it_returns_and_never_when_it_throws()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            var mediator = scope.ServiceProvider.GetRequiredService<Mediator>();

            await mediator.Send(new Asking { Tool = new Inner(), Notice = true });
            await Assert.ThrowsAsync<BusinessException>(() => mediator.Send(new Asking { Tool = new Inner(), Notice = true, FailAfter = true }));
        }

        Assert.Equal(["begin", "commit", "after the tool", "asked noticed", "begin", "commit", "after the tool"], log.Steps);
    }

    // Its caller already holds a transaction, so running apart would only tear the caller's
    // operation: sent from inside one, it joins.
    [Fact]
    public async Task An_outside_send_made_inside_an_operation_joins_it()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<BusinessException>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Consulting()));
        }

        Assert.Equal(["begin", "after the tool", "rollback"], log.Steps);
        Assert.Empty(ledger.Entries);
        Assert.Single(log.Scopes.Distinct());
    }

    // A store's transient failure while the unit begins (a session a restart ended) runs the
    // operation again on a fresh scope: nothing of the caller's had run, and only the attempt
    // that commits stands.
    [Fact]
    public async Task A_transient_failure_while_the_unit_begins_runs_the_operation_again_on_a_fresh_scope()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();
        var ledger = services.GetRequiredService<Ledger>();

        log.BeginFailures = 1;

        await using (var scope = services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Flaky());
        }

        Assert.Equal(["begin", "rollback", "begin", "commit"], log.Steps);
        Assert.Equal(["flaky 1"], ledger.Entries);
        Assert.Equal(1, services.GetRequiredService<Vendor>().Calls);
        Assert.Equal(2, log.Begun.Distinct().Count());
    }

    // Once the handler has started it may have called another system, which no rollback undoes:
    // a transient failure from there on undoes the operation and reaches the caller, run once.
    [Fact]
    public async Task A_transient_failure_inside_the_handler_reaches_the_caller_and_is_not_run_again()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<StoreRestarted>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Flaky { Failures = 1 }));
        }

        Assert.Equal(["begin", "rollback"], log.Steps);
        Assert.Equal(1, services.GetRequiredService<Vendor>().Calls);
        Assert.Empty(services.GetRequiredService<Ledger>().Entries);
    }

    [Fact]
    public async Task A_store_that_stops_answering_retry_hands_the_failure_to_the_caller()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        log.BeginFailures = int.MaxValue;

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<StoreRestarted>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Flaky()));
        }

        Assert.Equal(RecordingUnitOfWork.Retries + 1, log.Steps.Count(step => step == "begin"));
        Assert.Equal(0, services.GetRequiredService<Vendor>().Calls);
    }

    // A commit that fails has an outcome in doubt, so the operation is not run behind it.
    [Fact]
    public async Task A_commit_that_fails_is_not_run_again()
    {
        var services = Build();

        var log = services.GetRequiredService<Log>();

        log.FailCommit = true;

        await using (var scope = services.CreateAsyncScope())
        {
            await Assert.ThrowsAsync<StoreRestarted>(
                () => scope.ServiceProvider.GetRequiredService<Mediator>().Send(new Flaky()));
        }

        Assert.Equal(["begin", "commit", "rollback"], log.Steps);
    }

    static ServiceProvider Build()
    {
        var services = new ServiceCollection();

        services.AddMessaging();

        services.AddSingleton<Log>();
        services.AddSingleton<Ledger>();
        services.AddSingleton<Vendor>();
        services.AddScoped<ScopeMarker>();
        services.AddScoped<Book>();
        services.AddSingleton<Caller>();
        services.AddScoped<IUnitOfWork, RecordingUnitOfWork>();

        services.AddScoped<ISender<Outer>, InProcessSender<Outer>>();
        services.AddScoped<ISender<Inner>, InProcessSender<Inner>>();
        services.AddScoped<ISender<Failing>, InProcessSender<Failing>>();
        services.AddScoped<ISender<Forking>, InProcessSender<Forking>>();
        services.AddScoped<ISender<Watched>, InProcessSender<Watched>>();
        services.AddScoped<ISender<Counted, int>, InProcessSender<Counted, int>>();
        services.AddScoped<ISender<Remote>, RemoteSender>();
        services.AddScoped<ISender<Noticing>, InProcessSender<Noticing>>();
        services.AddScoped<ISender<Composing>, InProcessSender<Composing>>();
        services.AddScoped<ISender<Abandoned>, InProcessSender<Abandoned>>();
        services.AddScoped<ISender<Batch>, InProcessSender<Batch>>();
        services.AddScoped<ISender<Heard>, InProcessSender<Heard>>();
        services.AddScoped<ISender<Flaky>, InProcessSender<Flaky>>();
        services.AddScoped<ISender<Asking>, InProcessSender<Asking>>();
        services.AddScoped<ISender<Consulting>, InProcessSender<Consulting>>();

        services.AddScoped<IHandler<Outer>, OuterHandler>();
        services.AddScoped<IHandler<Inner>, InnerHandler>();
        services.AddScoped<IHandler<Failing>, FailingHandler>();
        services.AddScoped<IHandler<Forking>, ForkingHandler>();
        services.AddScoped<IHandler<Watched>, WatchedHandler>();
        services.AddScoped<IHandler<Counted, int>, CountedHandler>();
        services.AddScoped<IHandler<Noticing>, NoticingHandler>();
        services.AddScoped<IHandler<Composing>, ComposingHandler>();
        services.AddScoped<IHandler<Abandoned>, AbandonedHandler>();
        services.AddScoped<IHandler<Batch>, BatchHandler>();
        services.AddScoped<IHandler<Heard>, HeardHandler>();
        services.AddScoped<IHandler<Flaky>, FlakyHandler>();
        services.AddScoped<IHandler<Asking>, AskingHandler>();
        services.AddScoped<IHandler<Consulting>, ConsultingHandler>();

        services.AddScoped<IInterceptor<Watched>, WatchingInterceptor>();
        services.AddScoped<IInterceptor<Counted, int>, CountingInterceptor>();
        services.AddScoped<IInterceptor<Remote>, RemoteInterceptor>();
        services.AddScoped<IInterceptor<Asking>, AskingGate>();
        services.AddScoped<IValidator<Asking>, AskingRule>();

        return services.BuildServiceProvider();
    }

    sealed record Outer : IMessage;

    sealed record Inner : IMessage;

    sealed record Failing : IMessage;

    sealed record Forking : IMessage;

    sealed record Remote : IMessage;

    sealed record Noticing : IMessage
    {
        public bool Refuse { get; init; }

        public bool FailFirst { get; init; }
    }

    sealed record Composing : IMessage;

    sealed record Abandoned : IMessage
    {
        public bool Stop { get; init; }
    }

    sealed record Batch : IMessage
    {
        public required IMessage Item { get; init; }

        public IReadOnlyDictionary<string, string>? Headers { get; init; }

        public bool FailAfter { get; init; }

        public bool ThenJoin { get; init; }
    }

    sealed record Heard : IMessage;

    // A question to another system, answered over turns that each read the application.
    [OutsideUnitOfWork]
    sealed record Asking : IMessage
    {
        public required IMessage Tool { get; init; }

        public IReadOnlyDictionary<string, string>? Headers { get; init; }

        public bool FailAfter { get; init; }

        public bool Parallel { get; init; }

        public bool Notice { get; init; }

        public string? Gate { get; init; }

        public string? Rule { get; init; }

        [Range(0, 10)]
        public int Turns { get; init; }
    }

    sealed record Consulting : IMessage;

    sealed record Flaky : IMessage
    {
        public int Failures { get; init; }
    }

    // What a store's server restarting under it looks like, at this altitude.
    sealed class StoreRestarted : Exception;

    // The HTTP caller whose request is aborted while the operation runs.
    sealed class Caller : CancellationTokenSource;

    sealed record Watched : IMessage
    {
        public bool Refuse { get; init; }
    }

    sealed record Counted : IMessage<int>
    {
        public bool Refuse { get; init; }
    }

    sealed class Log
    {
        public List<Guid> Scopes { get; } = [];

        public List<string> Steps { get; } = [];

        public List<Guid> Begun { get; } = [];

        public bool FailCommit { get; set; }

        public int BeginFailures { get; set; }

        public int Runs { get; set; }

        public void Add(Guid scope)
        {
            lock (Scopes)
            {
                Scopes.Add(scope);
            }
        }

        public void Step(string step)
        {
            lock (Steps)
            {
                Steps.Add(step);
            }
        }
    }

    sealed class ScopeMarker
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    // The store everything durable ends up in — the database, at this altitude.
    sealed class Ledger
    {
        public List<string> Entries { get; } = [];

        public void Add(string entry)
        {
            lock (Entries)
            {
                Entries.Add(entry);
            }
        }

        public void Remove(IEnumerable<string> entries)
        {
            lock (Entries)
            {
                foreach (var entry in entries)
                {
                    Entries.Remove(entry);
                }
            }
        }
    }

    // Another system a handler calls: nothing the operation's rollback reaches.
    sealed class Vendor
    {
        int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public void Call()
        {
            Interlocked.Increment(ref _calls);
        }
    }

    // A write reaches the ledger at once and is undone by the scope's own unit — the shape a
    // DbContext has inside a transaction, where SaveChanges is visible immediately and durable
    // only at the commit. A write made through some other scope's book is nobody's to undo.
    sealed class Book
    {
        readonly Ledger _ledger;
        readonly List<string> _written = [];

        public Book(Ledger ledger)
        {
            _ledger = ledger;
        }

        public void Write(string entry)
        {
            _written.Add(entry);
            _ledger.Add(entry);
        }

        public void Keep()
        {
            _written.Clear();
        }

        public void Undo()
        {
            _ledger.Remove(_written);
            _written.Clear();
        }
    }

    sealed class RecordingUnitOfWork : IUnitOfWork
    {
        readonly Log _log;
        readonly Book _book;
        readonly ScopeMarker _marker;

        public RecordingUnitOfWork(Log log, Book book, ScopeMarker marker)
        {
            _log = log;
            _book = book;
            _marker = marker;
        }

        public Task Begin(CancellationToken cancellationToken)
        {
            _log.Step("begin");
            _log.Begun.Add(_marker.Id);

            if (_log.BeginFailures > 0)
            {
                _log.BeginFailures--;
                throw new StoreRestarted();
            }

            return Task.CompletedTask;
        }

        public const int Retries = 3;

        public Task Commit()
        {
            _log.Step("commit");

            if (_log.FailCommit)
            {
                throw new StoreRestarted();
            }

            _book.Keep();
            return Task.CompletedTask;
        }

        public Task Rollback()
        {
            _log.Step("rollback");
            _book.Undo();
            return Task.CompletedTask;
        }

        public TimeSpan? RetryAfter(Exception failure, int attempt)
        {
            return failure is StoreRestarted && attempt <= Retries ? TimeSpan.Zero : null;
        }
    }

    sealed class FlakyHandler : IHandler<Flaky>
    {
        readonly Mediator _mediator;
        readonly ScopeMarker _marker;
        readonly Book _book;
        readonly Log _log;
        readonly Vendor _vendor;

        public FlakyHandler(Mediator mediator, ScopeMarker marker, Book book, Log log, Vendor vendor)
        {
            _mediator = mediator;
            _marker = marker;
            _book = book;
            _log = log;
            _vendor = vendor;
        }

        public async Task Handle(Flaky message, CancellationToken cancellationToken = default)
        {
            var run = ++_log.Runs;

            _vendor.Call();
            _log.Add(_marker.Id);
            _book.Write("flaky " + run);

            await _mediator.Send(new Inner(), cancellationToken);

            if (run <= message.Failures)
            {
                throw new StoreRestarted();
            }
        }
    }

    sealed class OuterHandler : IHandler<Outer>
    {
        readonly Mediator _mediator;
        readonly ScopeMarker _marker;
        readonly Log _log;

        public OuterHandler(Mediator mediator, ScopeMarker marker, Log log)
        {
            _mediator = mediator;
            _marker = marker;
            _log = log;
        }

        public async Task Handle(Outer message, CancellationToken cancellationToken = default)
        {
            _log.Add(_marker.Id);

            await _mediator.Send(new Inner(), cancellationToken);
        }
    }

    sealed class InnerHandler : IHandler<Inner>
    {
        readonly ScopeMarker _marker;
        readonly Log _log;

        public InnerHandler(ScopeMarker marker, Log log)
        {
            _marker = marker;
            _log = log;
        }

        public async Task Handle(Inner message, CancellationToken cancellationToken = default)
        {
            // Long enough that two of these really overlap when a handler starts both before
            // awaiting either — the fork the guard exists for.
            await Task.Delay(30, cancellationToken);

            _log.Add(_marker.Id);
        }
    }

    sealed class FailingHandler : IHandler<Failing>
    {
        readonly Mediator _mediator;

        public FailingHandler(Mediator mediator)
        {
            _mediator = mediator;
        }

        public async Task Handle(Failing message, CancellationToken cancellationToken = default)
        {
            await _mediator.Send(new Inner(), cancellationToken);

            throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The step after the nested send says no."));
        }
    }

    sealed class NoticingHandler : IHandler<Noticing>
    {
        readonly AfterCommit _afterCommit;
        readonly Log _log;

        public NoticingHandler(AfterCommit afterCommit, Log log)
        {
            _afterCommit = afterCommit;
            _log = log;
        }

        public Task Handle(Noticing message, CancellationToken cancellationToken = default)
        {
            if (message.FailFirst)
            {
                _afterCommit.Register(() => throw new InvalidOperationException("A registration that throws is a bug, and the one behind it is not its victim."));
            }

            _afterCommit.Register(() =>
            {
                _log.Step("after-commit");

                return Task.CompletedTask;
            });

            if (message.Refuse)
                throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The handler says no after registering the work."));

            return Task.CompletedTask;
        }
    }

    sealed class AbandonedHandler : IHandler<Abandoned>
    {
        readonly Caller _caller;
        readonly Book _book;

        public AbandonedHandler(Caller caller, Book book)
        {
            _caller = caller;
            _book = book;
        }

        public async Task Handle(Abandoned message, CancellationToken cancellationToken = default)
        {
            _book.Write("abandoned");

            await _caller.CancelAsync();

            if (message.Stop)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    sealed class ComposingHandler : IHandler<Composing>
    {
        readonly Mediator _mediator;
        readonly Log _log;

        public ComposingHandler(Mediator mediator, Log log)
        {
            _mediator = mediator;
            _log = log;
        }

        public async Task Handle(Composing message, CancellationToken cancellationToken = default)
        {
            await _mediator.Send(new Noticing(), cancellationToken);

            _log.Step("after the nested send");
        }
    }

    sealed class BatchHandler : IHandler<Batch>
    {
        readonly Mediator _mediator;
        readonly ScopeMarker _marker;
        readonly Book _book;
        readonly Log _log;

        public BatchHandler(Mediator mediator, ScopeMarker marker, Book book, Log log)
        {
            _mediator = mediator;
            _marker = marker;
            _book = book;
            _log = log;
        }

        public async Task Handle(Batch message, CancellationToken cancellationToken = default)
        {
            _log.Add(_marker.Id);
            _book.Write("batch");

            try
            {
                await _mediator.SendApart(message.Item, message.Headers, cancellationToken);
            }
            catch (BusinessException)
            {
                _log.Step("item refused");
            }

            _log.Step("after the item");

            if (message.ThenJoin)
            {
                await _mediator.Send(new Outer(), cancellationToken);
            }

            if (message.FailAfter)
                throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The batch says no after its item committed."));
        }
    }

    sealed class AskingHandler : IHandler<Asking>
    {
        readonly Mediator _mediator;
        readonly ScopeMarker _marker;
        readonly Book _book;
        readonly Log _log;
        readonly AfterCommit _afterCommit;

        public AskingHandler(Mediator mediator, ScopeMarker marker, Book book, Log log, AfterCommit afterCommit)
        {
            _mediator = mediator;
            _marker = marker;
            _book = book;
            _log = log;
            _afterCommit = afterCommit;
        }

        public async Task Handle(Asking message, CancellationToken cancellationToken = default)
        {
            _log.Add(_marker.Id);

            if (message.Notice)
            {
                _afterCommit.Register(() =>
                {
                    _log.Step("asked noticed");

                    return Task.CompletedTask;
                });
            }
            else
            {
                _book.Write("asked");
            }

            if (message.Parallel)
            {
                await Task.WhenAll(
                    _mediator.Send(message.Tool, message.Headers, cancellationToken),
                    _mediator.Send(message.Tool, message.Headers, cancellationToken));
            }
            else
            {
                await _mediator.Send(message.Tool, message.Headers, cancellationToken);
            }

            _log.Step("after the tool");

            if (message.FailAfter)
                throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The question fails after its tool committed."));
        }
    }

    sealed class ConsultingHandler : IHandler<Consulting>
    {
        readonly Mediator _mediator;
        readonly ScopeMarker _marker;
        readonly Log _log;

        public ConsultingHandler(Mediator mediator, ScopeMarker marker, Log log)
        {
            _mediator = mediator;
            _marker = marker;
            _log = log;
        }

        public async Task Handle(Consulting message, CancellationToken cancellationToken = default)
        {
            _log.Add(_marker.Id);

            await _mediator.Send(new Asking { Tool = new Watched(), FailAfter = true }, cancellationToken);
        }
    }

    sealed class AskingGate : IInterceptor<Asking>
    {
        readonly Ledger _ledger;

        public AskingGate(Ledger ledger)
        {
            _ledger = ledger;
        }

        public Task Invoke(Asking message, PipelineDelegate<Asking> next, CancellationToken cancellationToken)
        {
            if (message.Gate is not null)
                throw new BusinessException(SecurityProblem.Forbidden(nameof(Asking)));

            if (message.Rule is not null || message.Turns > 10)
                _ledger.Add("gate");

            return next(message, cancellationToken);
        }
    }

    sealed class AskingRule : IValidator<Asking>
    {
        public Task<Problem?> Validate(Asking message, CancellationToken cancellationToken)
        {
            return Task.FromResult<Problem?>(
                message.Rule is null ? null : BusinessProblem.RuleViolation("Refused", "The rule refuses the question."));
        }
    }

    sealed class HeardHandler : IHandler<Heard>
    {
        readonly MessageContextAccessor _context;
        readonly Log _log;

        public HeardHandler(MessageContextAccessor context, Log log)
        {
            _context = context;
            _log = log;
        }

        public Task Handle(Heard message, CancellationToken cancellationToken = default)
        {
            _log.Step("heard " + _context.Context?.GetHeader("Correlation"));

            return Task.CompletedTask;
        }
    }

    sealed class ForkingHandler : IHandler<Forking>
    {
        readonly Mediator _mediator;

        public ForkingHandler(Mediator mediator)
        {
            _mediator = mediator;
        }

        public Task Handle(Forking message, CancellationToken cancellationToken = default)
        {
            return Task.WhenAll(
                _mediator.Send(new Inner(), cancellationToken),
                _mediator.Send(new Inner(), cancellationToken));
        }
    }

    sealed class WatchedHandler : IHandler<Watched>
    {
        readonly ScopeMarker _marker;
        readonly Book _book;
        readonly Log _log;

        public WatchedHandler(ScopeMarker marker, Book book, Log log)
        {
            _marker = marker;
            _book = book;
            _log = log;
        }

        public Task Handle(Watched message, CancellationToken cancellationToken = default)
        {
            _log.Add(_marker.Id);
            _book.Write("handler");

            if (message.Refuse)
                throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The handler says no after the interceptor already wrote."));

            return Task.CompletedTask;
        }
    }

    sealed class CountedHandler : IHandler<Counted, int>
    {
        readonly Book _book;

        public CountedHandler(Book book)
        {
            _book = book;
        }

        public Task<int> Handle(Counted message, CancellationToken cancellationToken = default)
        {
            _book.Write("handler");

            if (message.Refuse)
                throw new BusinessException(BusinessProblem.RuleViolation("Refused", "The handler says no after the interceptor already wrote."));

            return Task.FromResult(1);
        }
    }

    // Writes before next() so the handler's refusal comes after it: what the interceptor left
    // behind is the whole question. CustomerInterceptor writes after next() instead, which is
    // the same seam read from the other side — either way the write belongs to the operation.
    sealed class WatchingInterceptor : IInterceptor<Watched>
    {
        readonly ScopeMarker _marker;
        readonly Book _book;
        readonly Log _log;

        public WatchingInterceptor(ScopeMarker marker, Book book, Log log)
        {
            _marker = marker;
            _book = book;
            _log = log;
        }

        public Task Invoke(Watched message, PipelineDelegate<Watched> next, CancellationToken cancellationToken)
        {
            _log.Add(_marker.Id);
            _book.Write("interceptor");

            return next(message, cancellationToken);
        }
    }

    sealed class CountingInterceptor : IInterceptor<Counted, int>
    {
        readonly Book _book;

        public CountingInterceptor(Book book)
        {
            _book = book;
        }

        public Task<int> Invoke(Counted message, PipelineDelegate<Counted, int> next, CancellationToken cancellationToken)
        {
            _book.Write("interceptor");

            return next(message, cancellationToken);
        }
    }

    sealed class RemoteInterceptor : IInterceptor<Remote>
    {
        readonly ScopeMarker _marker;
        readonly Book _book;
        readonly Log _log;

        public RemoteInterceptor(ScopeMarker marker, Book book, Log log)
        {
            _marker = marker;
            _book = book;
            _log = log;
        }

        public Task Invoke(Remote message, PipelineDelegate<Remote> next, CancellationToken cancellationToken)
        {
            _log.Add(_marker.Id);
            _book.Write("interceptor");

            return next(message, cancellationToken);
        }
    }

    sealed class RemoteSender : ISender<Remote>
    {
        public Task Send(Remote message, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }
}
