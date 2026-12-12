// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NSail.Data;

namespace NSail.BaseServices.WebApi.Tests;

/// <summary>What the install's record about a tenant says the tenant is ENTITLED to, read on a
/// real host behind the real pipeline: the bag is a jsonb column a program outside the app
/// writes, the gate reads it through the composed <c>FeatureProvider</c>, and every answer the
/// bag does not positively close is the permissive one — which is the state of the whole fleet
/// the day the column ships.</summary>
public sealed class TenantEntitlementTests(TenantEntitlementHosts hosts) : IClassFixture<TenantEntitlementHosts>
{
    // A slug per test on hosts the class shares: the row is the tenant's, so no test reads
    // another's.
    readonly string _slug = "t" + Guid.NewGuid().ToString("N")[..12];

    [Fact]
    public async Task A_tenant_with_no_row_has_every_feature_and_no_ceiling()
    {
        var host = hosts.SingleDb;

        var bag = await Bag(host);

        Assert.True(bag.WhatsApp);
        Assert.Null(bag.Organizations);
    }

    [Fact]
    public async Task A_row_carrying_no_bag_reads_the_same_as_no_row()
    {
        var host = hosts.SingleDb;

        await State(host, new TenantState { Plan = "starter" });

        var bag = await Bag(host);

        Assert.True(bag.WhatsApp);
        Assert.Null(bag.Organizations);
    }

    [Fact]
    public async Task A_flag_the_bag_closes_comes_back_closed_and_the_ceiling_beside_it_stands()
    {
        var host = hosts.SingleDb;

        await State(host, new TenantState
        {
            Plan = "starter",
            Entitlements = """{"whatsapp": false, "organizations.max": 3}""",
            EntitlementsUpdatedAt = DateTime.UtcNow,
        });

        var bag = await Bag(host);

        Assert.False(bag.WhatsApp);
        Assert.Equal(3m, bag.Organizations);
    }

    /// <summary>A key this version has never heard of changes nothing, which is what lets the
    /// fleet's writer run ahead of the cells it writes to.</summary>
    [Fact]
    public async Task A_key_the_install_does_not_know_is_carried_and_ignored()
    {
        var host = hosts.SingleDb;

        await State(host, new TenantState { Entitlements = """{"sold.next.year": false}""" });

        var bag = await Bag(host);

        Assert.True(bag.WhatsApp);
        Assert.Null(bag.Organizations);
    }

    /// <summary>Under a mode that resolves no tenant there is no row to read and no
    /// <c>TenantStates</c> registered at all — the provider still resolves and still answers,
    /// because an install with one customer must behave as it did before the bag existed.</summary>
    [Fact]
    public async Task A_mode_that_resolves_no_tenant_answers_the_permissive_bag()
    {
        var host = hosts.None;

        using var response = await host.Client.SendAsync(host.Get("/entitlements", tenant: null));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var bag = (await response.Content.ReadFromJsonAsync<Bag>())!;

        Assert.True(bag.WhatsApp);
        Assert.Null(bag.Organizations);
    }

    async Task<Bag> Bag(TenancyHost host)
    {
        using var response = await host.Client.SendAsync(host.Get("/entitlements", _slug));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        return (await response.Content.ReadFromJsonAsync<Bag>())!;
    }

    // What whoever operates the fleet does, as TenantStateTests does it: the row is written by
    // the tenant's own key and replaced whole, because the columns are that writer's contract.
    async Task State(TenancyHost host, TenantState row)
    {
        await using var scope = host.Services.CreateAsyncScope();

        var db = scope.ServiceProvider.GetRequiredService<DbContext>();
        var key = TenantKey.For(_slug);

        if (await db.Set<TenantState>().FirstOrDefaultAsync(existing => existing.TenantId == key) is { } held)
        {
            db.Remove(held);

            await db.SaveChangesAsync();
        }

        row.TenantId = key;

        db.Add(row);

        await db.SaveChangesAsync();
    }
}

/// <summary>The installs <see cref="TenantEntitlementTests"/> shares, each paying its migration
/// chain once.</summary>
public sealed class TenantEntitlementHosts : IAsyncLifetime
{
    public TenancyHost SingleDb { get; private set; } = null!;

    public TenancyHost None { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        try
        {
            SingleDb = await TenancyHost.Start(TenancyMode.SingleDb);
            None = await TenancyHost.Start(TenancyMode.None);
        }
        catch
        {
            await DisposeAsync();
            throw;
        }
    }

    public async Task DisposeAsync()
    {
        var failures = new List<Exception>();
        foreach (var host in new TenancyHost?[] { SingleDb, None })
        {
            try
            {
                if (host is not null)
                {
                    await host.DisposeAsync();
                }
            }
            catch (Exception ex)
            {
                failures.Add(ex);
            }
        }

        if (failures.Count > 0)
        {
            throw new AggregateException(failures);
        }
    }
}
