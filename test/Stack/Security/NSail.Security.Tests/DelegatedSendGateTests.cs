// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.Extensions.DependencyInjection;
using NSail.Messaging;
using NSail.Messaging.Annotations;
using NSail.Messaging.Runtime;
using NSail.Messaging.Runtime.Sending;
using NSail.Messaging.Runtime.UnitOfWork;
using NSail.Problems;

namespace NSail.Security.Tests;

[OutsideUnitOfWork]
public sealed class CloseHoursOutside : IMessage
{
}

// Granted across every organization, and closes the hours through the narrower CloseHours.
public sealed class CloseBranch : IMessage
{
}

public sealed class TidyHours : IMessage
{
}

// Who derives the withdrawal, and when.
internal enum Derives
{
    InHandler,
    AfterCommit,
    AfterCommitOrNow,
    ReactionAfterCommit,
    BehindReactionAfterCommit,
}

// What each case turns on: whether the derived send is marked, whether it is sent apart (an
// operation of its own) or not, and who derives it; and whether CloseBranch closes the hours apart.
internal sealed class Delegation
{
    public bool Delegated;
    public bool Apart;
    public Derives Derives;
    public bool HoursApart;
}

// What the sends behind the door saw: the session, and the verdict the org filter would read.
internal sealed class Seen
{
    public Session? Session;
    public int Withdrawn;
    public int Counted;
    public (bool FieldsVetted, bool EveryOrganization)? InsideDelegation;
    public (bool FieldsVetted, bool EveryOrganization)? InsideReaction;
    public List<bool> EveryOrganizationInside = [];
    public BusinessException? Refusal;
}

// The withdrawal each case derives, made now or left for after the commit.
internal sealed class Withdrawal
{
    readonly Mediator _mediator;
    readonly Delegation _delegation;
    readonly AfterCommit _afterCommit;
    readonly Seen _seen;

    public Withdrawal(Mediator mediator, Delegation delegation, AfterCommit afterCommit, Seen seen)
    {
        _mediator = mediator;
        _delegation = delegation;
        _afterCommit = afterCommit;
        _seen = seen;
    }

    public Task Make(CancellationToken cancellationToken)
    {
        return _delegation.Delegated
            ? DelegatedSend.Run(() => Withdraw(cancellationToken))
            : Withdraw(cancellationToken);
    }

    public void Register()
    {
        _afterCommit.Register(MakeAndNoteRefusal);
    }

    public Task RegisterOrRun(CancellationToken cancellationToken)
    {
        return _afterCommit.RegisterOrRun(_ => MakeAndNoteRefusal(), cancellationToken);
    }

    // The drain swallows a failure, so a refusal is noted where it is raised.
    async Task MakeAndNoteRefusal()
    {
        try
        {
            await Make(CancellationToken.None);
        }
        catch (BusinessException refusal)
        {
            _seen.Refusal = refusal;

            throw;
        }
    }

    Task Withdraw(CancellationToken cancellationToken)
    {
        if (_delegation.Apart)
        {
            return _mediator.SendApart(new WithdrawMirror(), cancellationToken);
        }

        return _mediator.Send(new WithdrawMirror(), cancellationToken);
    }
}

internal sealed class DelegatingHandler : IHandler<CloseHours>, IHandler<CloseHoursOutside>
{
    readonly Mediator _mediator;
    readonly Delegation _delegation;
    readonly Withdrawal _withdrawal;

    public DelegatingHandler(Mediator mediator, Delegation delegation, Withdrawal withdrawal)
    {
        _mediator = mediator;
        _delegation = delegation;
        _withdrawal = withdrawal;
    }

    public Task Handle(CloseHours message, CancellationToken cancellationToken = default)
    {
        return Close(cancellationToken);
    }

    public Task Handle(CloseHoursOutside message, CancellationToken cancellationToken = default)
    {
        return Close(cancellationToken);
    }

    async Task Close(CancellationToken cancellationToken)
    {
        await _mediator.Publish(new HoursClosed(), cancellationToken);

        switch (_delegation.Derives)
        {
            case Derives.InHandler:
                await _withdrawal.Make(cancellationToken);
                break;

            case Derives.AfterCommit:
                _withdrawal.Register();
                break;

            case Derives.AfterCommitOrNow:
                await _withdrawal.RegisterOrRun(cancellationToken);
                break;
        }
    }
}

internal sealed class ClosingBranch : IHandler<CloseBranch>
{
    readonly Mediator _mediator;
    readonly Delegation _delegation;
    readonly Withdrawal _withdrawal;

    public ClosingBranch(Mediator mediator, Delegation delegation, Withdrawal withdrawal)
    {
        _mediator = mediator;
        _delegation = delegation;
        _withdrawal = withdrawal;
    }

    public async Task Handle(CloseBranch message, CancellationToken cancellationToken = default)
    {
        if (_delegation.HoursApart)
        {
            await _mediator.SendApart(new CloseHours(), cancellationToken);

            return;
        }

        _withdrawal.Register();

        await _mediator.Send(new CloseHours(), cancellationToken);
    }
}

internal sealed class TidyingHours : IHandler<TidyHours>
{
    readonly Withdrawal _withdrawal;

    public TidyingHours(Withdrawal withdrawal)
    {
        _withdrawal = withdrawal;
    }

    public Task Handle(TidyHours message, CancellationToken cancellationToken = default)
    {
        _withdrawal.Register();

        return Task.CompletedTask;
    }
}

internal sealed class ObservingReaction : IHandler<HoursClosed>
{
    readonly Mediator _mediator;
    readonly Delegation _delegation;
    readonly Withdrawal _withdrawal;
    readonly Seen _seen;

    public ObservingReaction(Mediator mediator, Delegation delegation, Withdrawal withdrawal, Seen seen)
    {
        _mediator = mediator;
        _delegation = delegation;
        _withdrawal = withdrawal;
        _seen = seen;
    }

    public async Task Handle(HoursClosed message, CancellationToken cancellationToken = default)
    {
        _seen.InsideReaction = (AmbientAuthorization.FieldsVetted, AmbientAuthorization.EveryOrganization);

        switch (_delegation.Derives)
        {
            case Derives.ReactionAfterCommit:
                _withdrawal.Register();
                break;

            case Derives.BehindReactionAfterCommit:
                await _mediator.Send(new TidyHours(), cancellationToken);
                break;
        }
    }
}

internal sealed class ObservingWithdrawal : IHandler<WithdrawMirror>
{
    readonly Mediator _mediator;
    readonly SessionProvider _sessions;
    readonly Seen _seen;

    public ObservingWithdrawal(Mediator mediator, SessionProvider sessions, Seen seen)
    {
        _mediator = mediator;
        _sessions = sessions;
        _seen = seen;
    }

    public async Task Handle(WithdrawMirror message, CancellationToken cancellationToken = default)
    {
        _seen.Session = _sessions.Session;
        _seen.InsideDelegation = (AmbientAuthorization.FieldsVetted, AmbientAuthorization.EveryOrganization);
        _seen.EveryOrganizationInside.Add(AmbientAuthorization.EveryOrganization);

        await _mediator.Send(new CountMirrors(), cancellationToken);

        _seen.Withdrawn++;
    }
}

internal sealed class ObservingCount : IHandler<CountMirrors, int>
{
    readonly Seen _seen;

    public ObservingCount(Seen seen)
    {
        _seen = seen;
    }

    public Task<int> Handle(CountMirrors message, CancellationToken cancellationToken = default)
    {
        _seen.Counted++;

        return Task.FromResult(_seen.Counted);
    }
}

/// <summary>A delegated send: the handler of a send the gate passed marks what it derives, the
/// gate does not ask the caller's grants again for it or for anything behind it, and the
/// session stays the caller's. The caller here is granted the closing messages alone;
/// WithdrawMirror, CountMirrors and TidyHours are ungranted throughout.</summary>
public sealed class DelegatedSendGateTests
{
    static readonly Session Caller = new()
    {
        IsAuthenticated = true,
        UserId = Guid.NewGuid(),
        PartyId = Guid.NewGuid(),
        Roles = ["psicologa"],
    };

    static ServiceProvider Build(
        Seen seen,
        bool delegated,
        bool everyOrganization = false,
        bool apart = false,
        Derives derives = Derives.InHandler,
        bool hoursApart = false)
    {
        var services = new ServiceCollection();

        services.AddMessaging();
        services.AddSingleton<SessionProvider>(new FixedSessionProvider(Caller));
        services.AddSecurityEnforcement();
        services.AcceptPermissiveProviders();

        foreach (var type in new[]
        {
            typeof(CloseHours),
            typeof(CloseHoursOutside),
            typeof(CloseBranch),
            typeof(HoursClosed),
            typeof(TidyHours),
            typeof(WithdrawMirror),
            typeof(CountMirrors),
        })
        {
            services.AddSingleton(new PolicyHandlerFactory(type, policy => new FlatPolicyHandler(policy)));
            services.AddSingleton(new MessageRegistration(type));
        }

        services.AddBuiltInPolicy(new Policy
        {
            Name = "Psychologists close their own hours",
            Messages = ["Security.Tests.CloseHours", "Security.Tests.CloseHoursOutside"],
            Audience = new PolicyAudience { HasRole = "psicologa" },
            EveryOrganization = everyOrganization,
        });

        services.AddBuiltInPolicy(new Policy
        {
            Name = "Psychologists close a branch",
            Messages = ["Security.Tests.CloseBranch"],
            Audience = new PolicyAudience { HasRole = "psicologa" },
            EveryOrganization = true,
        });

        services.AddSingleton(seen);
        services.AddSingleton(new Delegation
        {
            Delegated = delegated,
            Apart = apart,
            Derives = derives,
            HoursApart = hoursApart,
        });
        services.AddScoped<Withdrawal>();

        services.AddScoped<ISender<CloseHoursOutside>, InProcessSender<CloseHoursOutside>>();
        services.AddScoped<ISender<CloseBranch>, InProcessSender<CloseBranch>>();
        services.AddScoped<ISender<TidyHours>, InProcessSender<TidyHours>>();
        services.AddScoped<ISender<CloseHours>, InProcessSender<CloseHours>>();
        services.AddScoped<ISender<WithdrawMirror>, InProcessSender<WithdrawMirror>>();
        services.AddScoped<ISender<CountMirrors, int>, InProcessSender<CountMirrors, int>>();

        services.AddScoped<IHandler<CloseHours>, DelegatingHandler>();
        services.AddScoped<IHandler<CloseHoursOutside>, DelegatingHandler>();
        services.AddScoped<IHandler<CloseBranch>, ClosingBranch>();
        services.AddScoped<IHandler<TidyHours>, TidyingHours>();
        services.AddScoped<IHandler<HoursClosed>, ObservingReaction>();
        services.AddScoped<IHandler<WithdrawMirror>, ObservingWithdrawal>();
        services.AddScoped<IHandler<CountMirrors, int>, ObservingCount>();

        return services.BuildServiceProvider();
    }

    /// <summary>AC1: the delegated send runs, the send its own handler makes runs behind it,
    /// and the session inside is the caller's — not a system session.</summary>
    [Fact]
    public async Task A_delegated_send_and_the_sends_behind_it_run_as_the_caller()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true);

        await services.GetRequiredService<Mediator>().Send(new CloseHours());

        Assert.Equal(1, seen.Withdrawn);
        Assert.Equal(1, seen.Counted);
        Assert.NotNull(seen.Session);
        Assert.False(seen.Session.IsSystem);
        Assert.Equal(Caller.PartyId, seen.Session.PartyId);
        Assert.Equal(Caller.UserId, seen.Session.UserId);
    }

    /// <summary>AC2: the same ungranted message, sent by the caller herself.</summary>
    [Fact]
    public async Task The_ungranted_message_sent_by_the_caller_is_refused()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true);

        var refusal = await Assert.ThrowsAsync<BusinessException>(
            () => services.GetRequiredService<Mediator>().Send(new WithdrawMirror()));

        Assert.Equal("Forbidden", refusal.Code);
        Assert.Equal(403, refusal.Status);
        Assert.Equal(0, seen.Withdrawn);
    }

    /// <summary>AC2: the same ungranted message, sent by the handler without marking it.</summary>
    [Fact]
    public async Task The_ungranted_message_sent_by_the_handler_undelegated_is_refused()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: false);

        var refusal = await Assert.ThrowsAsync<BusinessException>(
            () => services.GetRequiredService<Mediator>().Send(new CloseHours()));

        Assert.Equal("Forbidden", refusal.Code);
        Assert.Equal(403, refusal.Status);
        Assert.Equal(0, seen.Withdrawn);
    }

    /// <summary>AC3: a delegation opened where no gated send runs — here the test body, as a
    /// page or a job would — opens nothing, before a gated send in the same flow and after
    /// one has completed.</summary>
    [Fact]
    public async Task A_delegation_opened_outside_a_gated_send_opens_nothing()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true);
        var mediator = services.GetRequiredService<Mediator>();

        var before = await Assert.ThrowsAsync<BusinessException>(
            () => DelegatedSend.Run(() => mediator.Send(new WithdrawMirror())));

        Assert.Equal(403, before.Status);
        Assert.False(DelegatedSend.Active);

        await mediator.Send(new CloseHours());

        var after = await Assert.ThrowsAsync<BusinessException>(
            () => DelegatedSend.Run(() => mediator.Send(new CountMirrors())));

        Assert.Equal(403, after.Status);
        Assert.Equal(1, seen.Counted);
    }

    /// <summary>AC4: behind a delegated send the org filter reads what it reads behind a
    /// reaction in the same flow — the verdict of the door, never a wider one of its own.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_delegated_send_reads_the_org_filter_as_a_reaction_does(bool everyOrganization)
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true, everyOrganization);

        await services.GetRequiredService<Mediator>().Send(new CloseHours());

        Assert.NotNull(seen.InsideReaction);
        Assert.Equal(seen.InsideReaction, seen.InsideDelegation);
        Assert.Equal(everyOrganization, seen.InsideDelegation!.Value.EveryOrganization);
    }

    /// <summary>A send apart — an operation of its own from inside the handler's — is judged as
    /// the nested send is: delegated, it runs as the caller with the door's verdict behind it.</summary>
    [Fact]
    public async Task A_delegated_send_apart_runs_as_the_caller_under_the_doors_verdict()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true, apart: true);

        await services.GetRequiredService<Mediator>().Send(new CloseHours());

        Assert.Equal(1, seen.Withdrawn);
        Assert.Equal(1, seen.Counted);
        Assert.NotNull(seen.Session);
        Assert.Equal(Caller.PartyId, seen.Session.PartyId);
        Assert.Equal(seen.InsideReaction, seen.InsideDelegation);
    }

    /// <summary>Undelegated, the send apart is the caller's own and the gate refuses it.</summary>
    [Fact]
    public async Task An_undelegated_send_apart_of_the_ungranted_message_is_refused()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: false, apart: true);

        var refusal = await Assert.ThrowsAsync<BusinessException>(
            () => services.GetRequiredService<Mediator>().Send(new CloseHours()));

        Assert.Equal("Forbidden", refusal.Code);
        Assert.Equal(0, seen.Withdrawn);
    }

    /// <summary>Left for after the commit by the handler, by a reaction to the event it published
    /// or by a send behind that reaction, the delegated send runs as it does inside the
    /// handler.</summary>
    [Theory]
    [InlineData(Derives.AfterCommit, false)]
    [InlineData(Derives.AfterCommit, true)]
    [InlineData(Derives.AfterCommitOrNow, true)]
    [InlineData(Derives.ReactionAfterCommit, true)]
    [InlineData(Derives.BehindReactionAfterCommit, true)]
    internal async Task A_delegated_send_registered_for_after_the_commit_runs_as_the_caller(Derives derives, bool apart)
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true, apart: apart, derives: derives);

        await services.GetRequiredService<Mediator>().Send(new CloseHours());

        AssertWithdrawnAsTheCaller(seen);
    }

    [Fact]
    public async Task A_delegated_send_registered_in_a_send_apart_runs_as_the_caller()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true, derives: Derives.AfterCommit);

        await services.GetRequiredService<Mediator>().SendApart(new CloseHours());

        AssertWithdrawnAsTheCaller(seen);
    }

    [Fact]
    public async Task A_delegated_send_registered_outside_a_unit_of_work_runs_as_the_caller()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true, derives: Derives.AfterCommit);

        await services.GetRequiredService<Mediator>().Send(new CloseHoursOutside());

        AssertWithdrawnAsTheCaller(seen);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_delegated_send_after_the_commit_reads_the_org_filter_as_a_reaction_does(bool everyOrganization)
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true, everyOrganization, derives: Derives.AfterCommit);

        await services.GetRequiredService<Mediator>().Send(new CloseHours());

        Assert.NotNull(seen.InsideReaction);
        Assert.Equal(seen.InsideReaction, seen.InsideDelegation);
        Assert.Equal(everyOrganization, seen.InsideDelegation!.Value.EveryOrganization);
    }

    /// <summary>One commit drains the registrations of a wide door and of a narrow one nested in
    /// it: each runs under its own.</summary>
    [Fact]
    public async Task Each_registration_of_one_operation_keeps_the_verdict_of_its_own_door()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true, derives: Derives.AfterCommit);

        await services.GetRequiredService<Mediator>().Send(new CloseBranch());

        Assert.Equal([true, false], seen.EveryOrganizationInside);
    }

    /// <summary>A narrow send apart from a wide door's handler drains on that handler's flow, whose
    /// verdict is the wider one.</summary>
    [Fact]
    public async Task A_send_aparts_registration_never_reads_the_wider_verdict_it_drains_under()
    {
        var seen = new Seen();

        var services = Build(seen, delegated: true, derives: Derives.AfterCommit, hoursApart: true);

        await services.GetRequiredService<Mediator>().Send(new CloseBranch());

        Assert.Equal([false], seen.EveryOrganizationInside);
    }

    [Theory]
    [InlineData(Derives.AfterCommit)]
    [InlineData(Derives.ReactionAfterCommit)]
    [InlineData(Derives.BehindReactionAfterCommit)]
    internal async Task An_undelegated_send_after_the_commit_is_refused(Derives derives)
    {
        var seen = new Seen();

        var services = Build(seen, delegated: false, derives: derives);

        await services.GetRequiredService<Mediator>().Send(new CloseHours());

        Assert.NotNull(seen.Refusal);
        Assert.Equal("Forbidden", seen.Refusal.Code);
        Assert.Equal(0, seen.Withdrawn);
    }

    [Fact]
    public async Task A_delegation_in_work_run_at_once_outside_an_operation_opens_nothing()
    {
        var seen = new Seen();

        await using var scope = Build(seen, delegated: true).CreateAsyncScope();

        var refusal = await Assert.ThrowsAsync<BusinessException>(
            () => scope.ServiceProvider.GetRequiredService<Withdrawal>().RegisterOrRun(CancellationToken.None));

        Assert.Equal(403, refusal.Status);
        Assert.Equal(0, seen.Withdrawn);
    }

    static void AssertWithdrawnAsTheCaller(Seen seen)
    {
        Assert.Null(seen.Refusal);
        Assert.Equal(1, seen.Withdrawn);
        Assert.Equal(1, seen.Counted);
        Assert.NotNull(seen.Session);
        Assert.False(seen.Session.IsSystem);
        Assert.Equal(Caller.PartyId, seen.Session.PartyId);
        Assert.Equal(Caller.UserId, seen.Session.UserId);
    }
}
