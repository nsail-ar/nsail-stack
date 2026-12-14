// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NSail.Consulting.Patients;
using NSail.Messaging;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.UnitOfWork;
using NSail.Metadata;
using NSail.Problems;
using NSail.Security;

namespace NSail.Telemetry.Tests;

// One span per Mediator operation, named for the message, nested the way the sends are.
public sealed class MessageSpanTests
{
    [Fact]
    public async Task A_send_is_one_span_named_by_area_feature_and_message()
    {
        using var recorder = new SpanRecorder();
        using var app = Harness.Host(credentialed: false, services =>
        {
            services.AddSingleton<IHandler<CreatePatient, Guid>>(new CreatePatientHandler());
        });

        await using var scope = app.Services.CreateAsyncScope();

        await Harness.Mediator(scope.ServiceProvider).Send(new CreatePatient("Juan Perez", "20123456789", "no notes"));

        var span = Assert.Single(recorder.Stopped);

        Assert.Equal("Consulting.Patients.CreatePatient", span.DisplayName);
        Assert.Equal(MessageSpan.Succeeded, span.GetTagItem(MessageSpan.OutcomeTag));
    }

    [Fact]
    public async Task A_nested_send_is_the_outer_sends_child()
    {
        using var recorder = new SpanRecorder();

        var outer = new CreatePatientHandler();

        using var app = Harness.Host(credentialed: false, services =>
        {
            services.AddSingleton<IHandler<CreatePatient, Guid>>(outer);
            services.AddSingleton<IHandler<ArchivePatient>>(new ArchivePatientHandler());
        });

        await using var scope = app.Services.CreateAsyncScope();

        var mediator = Harness.Mediator(scope.ServiceProvider);

        outer.Nested = () => mediator.Send(new ArchivePatient(Guid.NewGuid()));

        await mediator.Send(new CreatePatient("Juan Perez", "20123456789", string.Empty));

        var spans = recorder.Stopped;

        Assert.Equal(2, spans.Count);

        var inner = spans.Single(span => span.DisplayName == "Consulting.Patients.ArchivePatient");
        var parent = spans.Single(span => span.DisplayName == "Consulting.Patients.CreatePatient");

        Assert.Equal(parent.SpanId, inner.ParentSpanId);
        Assert.Equal(parent.TraceId, inner.TraceId);
    }

    [Fact]
    public async Task A_refusal_is_a_recorded_outcome_and_a_code()
    {
        using var recorder = new SpanRecorder();
        using var app = Harness.Host(credentialed: false);

        await using var scope = app.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<BusinessException>(() =>
            Harness.Mediator(scope.ServiceProvider).Send(new RefusedPatient()));

        var span = Assert.Single(recorder.Stopped);

        Assert.Equal(MessageSpan.Refused, span.GetTagItem(MessageSpan.OutcomeTag));
        Assert.Equal(RefusedPatientHandler.Code, span.GetTagItem(MessageSpan.ProblemTag));
    }

    // Every rule of the house refuses under the one Problem code "RuleViolation" and names
    // itself on the issue, so the code alone cannot tell two rules apart: what a reader needs
    // is the key the rule's own sentence lives at.
    [Fact]
    public async Task A_rule_names_itself_as_the_key_its_sentence_lives_at()
    {
        using var recorder = new SpanRecorder();
        using var app = Harness.Host(credentialed: false);

        await using var scope = app.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<BusinessException>(() =>
            Harness.Mediator(scope.ServiceProvider).Send(new RuledPatient()));

        var span = Assert.Single(recorder.Stopped);

        Assert.Equal(MessageSpan.Refused, span.GetTagItem(MessageSpan.OutcomeTag));
        Assert.Equal("RuleViolation", span.GetTagItem(MessageSpan.ProblemTag));
        Assert.Equal($"RuleViolation.{RuledPatientHandler.Rule}", span.GetTagItem(MessageSpan.RuleTag));

        // The issue's message is the one part of a refusal free to quote the value that caused
        // it, so no tag carries it.
        Assert.DoesNotContain("Juan Perez", span.TagObjects.Select(tag => tag.Value?.ToString() ?? string.Empty));
    }

    [Fact]
    public async Task A_problem_of_the_systems_own_is_a_failure_and_not_a_refusal()
    {
        using var recorder = new SpanRecorder();
        using var app = Harness.Host(credentialed: false, services =>
        {
            services.Replace(ServiceDescriptor.Singleton<IHandler<RefusedPatient>>(new UnavailablePatientHandler()));
        });

        await using var scope = app.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<BusinessException>(() =>
            Harness.Mediator(scope.ServiceProvider).Send(new RefusedPatient()));

        var span = Assert.Single(recorder.Stopped);

        Assert.Equal(MessageSpan.Failed, span.GetTagItem(MessageSpan.OutcomeTag));
        Assert.Equal("ExternalServiceUnavailable", span.GetTagItem(MessageSpan.ProblemTag));
    }

    [Fact]
    public async Task A_commit_that_fails_leaves_its_span_failed()
    {
        using var recorder = new SpanRecorder();
        using var app = Harness.Host(credentialed: false, services =>
        {
            services.AddSingleton<IHandler<CreatePatient, Guid>>(new CreatePatientHandler());
            services.AddScoped<IUnitOfWork, BrokenCommit>();
        });

        await using var scope = app.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Harness.Mediator(scope.ServiceProvider).Send(new CreatePatient("Juan Perez", "20123456789", string.Empty)));

        var span = Assert.Single(recorder.Stopped);

        Assert.Equal(MessageSpan.Failed, span.GetTagItem(MessageSpan.OutcomeTag));
        Assert.Equal(typeof(InvalidOperationException).FullName, span.GetTagItem(MessageSpan.FailureTag));
    }

    [Fact]
    public async Task A_commit_that_fails_fails_the_operation_and_not_what_it_sent_inside()
    {
        using var recorder = new SpanRecorder();

        var outer = new CreatePatientHandler();

        using var app = Harness.Host(credentialed: false, services =>
        {
            services.AddSingleton<IHandler<CreatePatient, Guid>>(outer);
            services.AddSingleton<IHandler<ArchivePatient>>(new ArchivePatientHandler());
            services.AddScoped<IUnitOfWork, BrokenCommit>();
        });

        await using var scope = app.Services.CreateAsyncScope();

        var mediator = Harness.Mediator(scope.ServiceProvider);

        outer.Nested = () => mediator.Send(new ArchivePatient(Guid.NewGuid()));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            mediator.Send(new CreatePatient("Juan Perez", "20123456789", string.Empty)));

        Assert.Equal(2, recorder.Stopped.Count);
        Assert.Equal(MessageSpan.Failed, recorder.Stopped.Single(span => span.DisplayName.EndsWith("CreatePatient")).GetTagItem(MessageSpan.OutcomeTag));
        Assert.Equal(MessageSpan.Succeeded, recorder.Stopped.Single(span => span.DisplayName.EndsWith("ArchivePatient")).GetTagItem(MessageSpan.OutcomeTag));
    }

    sealed class UnavailablePatientHandler : IHandler<RefusedPatient>
    {
        public Task Handle(RefusedPatient message, CancellationToken cancellationToken)
        {
            throw new BusinessException(ExternalProblem.ServiceUnavailable("storage"));
        }
    }

    sealed class BrokenCommit : IUnitOfWork
    {
        public Task Begin(CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }

        public Task Commit()
        {
            throw new InvalidOperationException("the commit was lost");
        }

        public Task Rollback()
        {
            return Task.CompletedTask;
        }

        public TimeSpan? RetryAfter(Exception failure, int attempt)
        {
            return null;
        }
    }

    [Fact]
    public async Task A_crash_is_the_exceptions_type_and_no_code()
    {
        using var recorder = new SpanRecorder();
        using var app = Harness.Host(credentialed: false);

        await using var scope = app.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Harness.Mediator(scope.ServiceProvider).Send(new CrashedPatient()));

        var span = Assert.Single(recorder.Stopped);

        Assert.Equal(MessageSpan.Failed, span.GetTagItem(MessageSpan.OutcomeTag));
        Assert.Equal(typeof(InvalidOperationException).FullName, span.GetTagItem(MessageSpan.FailureTag));
        Assert.Null(span.GetTagItem(MessageSpan.ProblemTag));
        Assert.Null(span.GetTagItem(MessageSpan.RuleTag));
    }

    [Fact]
    public async Task A_cancelled_send_is_its_own_outcome_and_not_an_error()
    {
        using var recorder = new SpanRecorder();
        using var app = Harness.Host(credentialed: false);

        await using var scope = app.Services.CreateAsyncScope();

        using var aborted = new CancellationTokenSource();

        await aborted.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            Harness.Mediator(scope.ServiceProvider).Send(new AbortedPatient(), aborted.Token));

        var span = Assert.Single(recorder.Stopped);

        Assert.Equal(MessageSpan.Cancelled, span.GetTagItem(MessageSpan.OutcomeTag));
        Assert.Equal(ActivityStatusCode.Unset, span.Status);
        Assert.Null(span.GetTagItem(MessageSpan.FailureTag));
    }

    [Fact]
    public async Task A_cancellation_the_caller_did_not_ask_for_is_a_failure()
    {
        using var recorder = new SpanRecorder();
        using var app = Harness.Host(credentialed: false);

        await using var scope = app.Services.CreateAsyncScope();

        await Assert.ThrowsAsync<TaskCanceledException>(() =>
            Harness.Mediator(scope.ServiceProvider).Send(new TimedOutPatient()));

        var span = Assert.Single(recorder.Stopped);

        Assert.Equal(MessageSpan.Failed, span.GetTagItem(MessageSpan.OutcomeTag));
        Assert.Equal(ActivityStatusCode.Error, span.Status);
    }

    // The tag the failure log is searched by: without it, "why did MY last action fail" has
    // no answer that is only the asker's.
    [Fact]
    public async Task A_send_names_the_acting_user()
    {
        var user = Guid.NewGuid();

        using var recorder = new SpanRecorder();

        // The session's provider is the composition's, never telemetry's: AddTelemetry
        // registers none and the interceptor resolves whatever is there, which on a real host
        // is whatever Iam composed.
        using var app = Harness.Host(credentialed: false, services =>
        {
            services.AddScoped<SessionProvider>();
            services.AddSingleton<IHandler<CreatePatient, Guid>>(new CreatePatientHandler());
        });

        await using var scope = app.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<SessionProvider>().Session = new Session
        {
            IsAuthenticated = true,
            UserId = user,
        };

        await Harness.Mediator(scope.ServiceProvider).Send(new CreatePatient("Juan Perez", "20123456789", "no notes"));

        // The string and not the Guid: it is the one form the specification admits for an
        // attribute, and it is literally what a search for this user's failures matches on.
        Assert.Equal(user.ToString(), Assert.Single(recorder.Stopped).GetTagItem(MessageSpan.UserTag));
    }

    // Absent and not empty: a search for one person's own operations must not match the ones
    // that were nobody's. Both ways there is nobody — a session with no user id, and a host
    // that composed no session provider at all, which is what AddBaseWebApi alone leaves.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_send_with_nobody_acting_names_nobody(bool composed)
    {
        using var recorder = new SpanRecorder();
        using var app = Harness.Host(credentialed: false, services =>
        {
            if (composed)
            {
                services.AddScoped<SessionProvider>();
            }

            services.AddSingleton<IHandler<CreatePatient, Guid>>(new CreatePatientHandler());
        });

        await using var scope = app.Services.CreateAsyncScope();

        await Harness.Mediator(scope.ServiceProvider).Send(new CreatePatient("Juan Perez", "20123456789", "no notes"));

        Assert.Null(Assert.Single(recorder.Stopped).GetTagItem(MessageSpan.UserTag));
    }

    // Whoever reads a failure back resolves the span's name through the message registry, which
    // is also what a policy grants, so the two renderings have to stay one. They are written
    // twice because MessageSpan holds a MetadataProvider and not a registry — a registry is the
    // whole composition — and this is what keeps them from drifting.
    [Fact]
    public void The_span_name_is_what_the_registry_calls_the_message()
    {
        Type[] messages = [typeof(CreatePatient), typeof(ArchivePatient), typeof(RefusedPatient)];

        var metadata = new MetadataProvider();
        var registry = new MessageRegistry(metadata, messages);

        foreach (var message in messages)
        {
            Assert.Equal(registry.KeyFor(message), MessageSpan.NameFor(metadata, message));
        }
    }

    // With nobody listening — every host that was handed no credential — the seam costs one
    // HasListeners check and does not even render the name.
    [Fact]
    public void Nothing_is_opened_when_nothing_listens()
    {
        Assert.Null(MessageSpan.Start(new MetadataProvider(), typeof(CreatePatient), null));

        using var recorder = new SpanRecorder();
        using var opened = MessageSpan.Start(new MetadataProvider(), typeof(CreatePatient), null);

        Assert.NotNull(opened);
    }
}
