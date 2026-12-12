// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Data;

namespace NSail.Background.Tests;

/// <summary>The fixture drain gives every item the flow the runner does: the tenant one item
/// entered is not the next one's.</summary>
public sealed class DeferredWorkDrainTests
{
    [Fact]
    public async Task An_unresolved_item_drained_after_a_resolved_one_sees_no_tenant()
    {
        await using var provider = Harness.Build(services =>
            {
                var tenancy = new TenancyOptions { Mode = TenancyMode.SingleDb, Tenants = "acme" };

                services.AddSingleton(tenancy);
                services.AddScoped<ResolvedTenancyProvider>();
                services.AddDeferredWork();
            },
            new LogRecorder());

        var queue = provider.GetRequiredService<DeferredWork>();
        var seen = new List<string?>();

        queue.Enqueue("Tests.Resolved", Tenant.For("acme"), (_, _) =>
        {
            seen.Add(AmbientTenant.Current.Slug);

            return Task.CompletedTask;
        });

        queue.Enqueue("Tests.Unresolved", Tenant.None, (_, _) =>
        {
            seen.Add(AmbientTenant.Current.Slug);

            return Task.CompletedTask;
        });

        await queue.DrainAll(provider.GetRequiredService<IServiceScopeFactory>());

        Assert.Equal(["acme", null], seen);
    }
}
