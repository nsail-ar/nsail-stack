// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSail.Data;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>A process that has just started, with every background job's first pass catching up
/// the same planted tenant at once: more callers than the pool holds connections (the host caps
/// it at 10), and a deploy's appended step pending. The touch's holder needs a second connection
/// for its seed, so a waiter that sat on one of its own inside the lock would starve it.</summary>
public sealed class FirstTouchPoolTests : IAsyncLifetime
{
    const string Slug = "norte";
    const int Callers = 20;

    // Past the pool's rent timeout, so a starved holder fails rather than hangs the run.
    static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    TenancyHost _host = null!;
    readonly List<TenancyHost> _deployed = [];

    public async Task InitializeAsync()
    {
        _host = await TenancyHost.Start(TenancyMode.SingleDb, bootstraps: true);

        using var touched = await _host.Client.SendAsync(_host.Get("/notes", Slug));

        touched.EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        foreach (var deployed in _deployed)
        {
            await deployed.DisposeAsync();
        }

        await _host.DisposeAsync();
    }

    [Fact]
    public async Task MoreCatchUpsThanThePoolHoldsAllReturnAndRunThePendingStepOnce()
    {
        var deployed = await Deploy();

        await Task.WhenAll(Enumerable.Range(0, Callers).Select(_ => CatchUp(deployed))).WaitAsync(Patience);

        Assert.Equal(["Reminder", "Welcome"], await Applied());
        Assert.Equal([$"reminder {Slug}", $"welcome {Slug}"], await Notes());
    }

    // Two processes over one database, each with its callers lined up: the lock is what crosses
    // between them, so the step still runs once.
    [Fact]
    public async Task TwoProcessesCatchingUpTogetherRunThePendingStepOnce()
    {
        var first = await Deploy();
        var second = await Deploy();

        await Task.WhenAll(Enumerable.Range(0, Callers).Select(caller => CatchUp(caller % 2 == 0 ? first : second))).WaitAsync(Patience);

        Assert.Equal(["Reminder", "Welcome"], await Applied());
        Assert.Equal([$"reminder {Slug}", $"welcome {Slug}"], await Notes());
    }

    async Task<TenancyHost> Deploy()
    {
        var deployed = await TenancyHost.Redeploy(_host, typeof(ReminderSeed));

        _deployed.Add(deployed);

        return deployed;
    }

    static async Task CatchUp(TenancyHost host)
    {
        await using var scope = host.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<ResolvedTenancyProvider>().Enter(Tenant.For(Slug));

        await scope.ServiceProvider.GetRequiredService<TenantBootstrap>().CatchUpCurrent();
    }

    async Task<IReadOnlyList<string>> Applied()
    {
        await using var scope = _host.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<ResolvedTenancyProvider>().Enter(Tenant.For(Slug));

        return await scope.ServiceProvider.GetRequiredService<DbContext>()
            .Set<AppliedSeedStep>()
            .Select(step => step.Step)
            .OrderBy(step => step)
            .ToListAsync();
    }

    async Task<IReadOnlyList<string>> Notes()
    {
        await using var scope = _host.Services.CreateAsyncScope();

        scope.ServiceProvider.GetRequiredService<ResolvedTenancyProvider>().Enter(Tenant.For(Slug));

        return await scope.ServiceProvider.GetRequiredService<DbContext>()
            .Set<Note>()
            .Select(note => note.Text)
            .OrderBy(text => text)
            .ToListAsync();
    }
}
