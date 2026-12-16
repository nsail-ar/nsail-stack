// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.ComponentModel.DataAnnotations;

namespace NSail.Data;

/// <summary>The <c>Tenancy:</c> section. <see cref="Mode"/> is what an install writes;
/// <see cref="Connection"/> and <see cref="Rows"/> are what the seam reads — two switches
/// derived independently, so nothing downstream ever branches on the mode itself.
/// <see cref="Product"/> and <see cref="Cell"/> are the cell's own half of a tenant database
/// name; a mode that connects per tenant is what makes them required.</summary>
public class TenancyOptions
{
    public TenancyMode Mode { get; set; }

    public string? Product { get; set; }

    public string? Cell { get; set; }

    /// <summary>The slugs this install holds, comma-separated — the roster
    /// (<see cref="TenantRoster"/>) that work outside a request sweeps and that a request's slug
    /// is checked against, off it a 404. Stated only where the wall is the tenant column: there,
    /// nothing else in the install knows who exists, because the rows cannot be asked. A mode
    /// that connects per tenant reads its databases instead and ignores this. Read once, at
    /// startup, so a slug the install cannot name is refused there.</summary>
    public string? Tenants { get; set; }

    /// <summary>The word the proxy writes beside the tenant header (<c>X-Proxy-Secret</c>). When
    /// set, a request whose tenant header does not arrive with it is refused 403 before any
    /// tenant is resolved or created, so a caller that reaches the app port directly cannot pick
    /// a tenant. Empty outside Development, a host that resolves tenants refuses to start.</summary>
    public string? ProxySecret { get; set; }

    /// <summary>How long a database that exists is remembered, in seconds.</summary>
    [Range(1, 3600)]
    public int DatabaseHitSeconds { get; set; } = 30;

    /// <summary>How long a database that does not exist is remembered, in seconds — shorter, so
    /// a tenant provisioned by Ops is served within this window.</summary>
    [Range(1, 3600)]
    public int DatabaseMissSeconds { get; set; } = 5;

    /// <summary>A file holding the same roster, one slug per line, unioned with
    /// <see cref="Tenants"/> and read again on the first sweep or request after it changes — so
    /// whoever provisions a tenant can write it where this install reads it and have its next visit served
    /// and the next tick sweep it, with no restart. An install that names none keeps
    /// <see cref="Tenants"/> alone and behaves as it always has, and a mode that connects per
    /// tenant reads its databases instead and ignores both. An install that names one
    /// <b>empties</b> <see cref="Tenants"/>: the union exists so that an install nobody has
    /// re-composed keeps sweeping what it sweeps today, and a slug left in both is pinned on the
    /// roster until a restart — which is how a tenant the file drops keeps its jobs. A named file
    /// that cannot be read whole, or that holds an entry that cannot be a slug, fails the sweep or
    /// the request that asked for it instead of answering from the part it could read — and whoever
    /// writes it replaces it <b>atomically</b>, beside it and renamed over it, never truncated and
    /// rewritten in place, because a sweep reading a half-written file would enter a shortened
    /// roster, or a cut slug no tenant owns, in silence.</summary>
    public string? TenantsFile { get; set; }

    /// <summary>How long this process holds what it read about a tenant
    /// (<see cref="TenantStateMemo"/>). It is the one knob over the gate's cost, and the one
    /// over how late a pause written from outside arrives: an install that suspends for abuse
    /// shortens it, one that only schedules maintenance can leave it alone. Refused at zero
    /// rather than read as "no memo" — a section with a stray key must not quietly put a
    /// primary-key lookup back on every request.</summary>
    [Range(1, 3600)]
    public int StateCacheSeconds { get; set; } = 120;

    /// <summary>Who a paused tenant is told to reach — the address or number whoever operates
    /// this install answers on, because it is the operator and not the tenant that lifts a
    /// pause. Shown as a line on the suspended page; empty means no line, which is the honest
    /// answer for an install that has nobody to name. A tenant that wants its own words puts
    /// them in <see cref="TenantState.Message"/>.</summary>
    public string? SupportContact { get; set; }

    /// <summary>Whether this install refuses to start when its Postgres role can bypass the
    /// tenant policies (<see cref="TenantPolicies"/>). Off by default, because provisioning a
    /// role that cannot bypass is an operator pass on a live box and a release must not take a
    /// cell down for work it has not been given yet: the install starts, warns, and reports the
    /// wall as off. A cell that HAS done the pass states this where it states
    /// <see cref="Mode"/>, and gets the hard guarantee instead of a log line.</summary>
    public bool RequireRowSecurity { get; set; }

    public TenancyScope Connection
    {
        get
        {
            return Mode switch
            {
                TenancyMode.MultiDb => TenancyScope.Tenant,
                _ => TenancyScope.Install,
            };
        }
    }

    public TenancyScope Rows
    {
        get
        {
            return Mode switch
            {
                TenancyMode.SingleDb => TenancyScope.Tenant,
                _ => TenancyScope.Install,
            };
        }
    }
}
