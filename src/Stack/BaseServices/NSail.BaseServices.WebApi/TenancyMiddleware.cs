// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Security.Cryptography;
using System.Text;
using NSail.Data;

namespace NSail.BaseServices.WebApi;

/// <summary>Who the tenant is, decided before anything else in the pipeline runs. Where
/// <c>Tenancy:ProxySecret</c> is set the first decision is whether the caller proved to be the
/// proxy: a request without it in <c>X-Proxy-Secret</c> is refused 403 before any tenant is
/// resolved or created. The proxy
/// is the whitelist and this header is its word — the app never parses the Host, so a
/// wildcard demo label and a custom domain arrive indistinguishable, two sources of one
/// header. Under a per-tenant connection an unknown slug has no database, and no database is a
/// 404 answered here, ahead of authentication, so nothing about an install that does not exist
/// is reachable. Where the wall is the tenant column instead there is no database to find, so a
/// slug's key derives from it and the install's declared roster (<see cref="TenantRoster"/>) is
/// what it is checked against: off the roster is the same 404, before anything is planted for it,
/// and a roster that cannot be read fails the request. A cell that declares none has only the
/// proxy's whitelist, and a well-formed slug IS its tenant. A malformed one is refused in every
/// mode rather than repaired. The tenant's first touch runs here, on the host's stopping token
/// rather than the request's, so a caller that leaves mid-touch does not cancel it. Installed by
/// every mode that resolves a tenant: under <c>None</c> no header is read at all.</summary>
public sealed class TenancyMiddleware : IMiddleware
{
    public const string TenantHeader = "X-NSail-Tenant";

    // Not X-NSail-*: every header of that prefix becomes a delivery header, and the secret must
    // never travel into one.
    public const string ProxySecretHeader = "X-Proxy-Secret";

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        // Resolved per request rather than injected, exactly as the gate beside it is: this
        // middleware is registered by every host and installed by only some, and a constructor
        // dependency on a service that a mode does not register fails the container's own
        // startup validation for hosts that never install it.
        var services = context.RequestServices;

        if (services.GetService<TenancyOptions>()?.ProxySecret is { } secret
            && !string.IsNullOrWhiteSpace(secret)
            && !Proven(context.Request.Headers[ProxySecretHeader].ToString(), secret))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;

            return;
        }

        // ToString rather than the first value: a request carrying the header twice renders as
        // one comma-joined word, which no slug can be, so a smuggled second copy is refused
        // instead of silently outranking — or being outranked by — the proxy's own.
        var slug = context.Request.Headers[TenantHeader].ToString();

        var tenant = services.GetService<TenantDatabases>() is { } databases
            ? await databases.Resolve(slug, context.RequestAborted)
            : await Resolve(slug, services.GetService<TenantRoster>(), context.RequestAborted);

        if (tenant is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;

            return;
        }

        services.GetRequiredService<ResolvedTenancyProvider>().Enter(tenant);

        // The first touch is the tenant's work, not this caller's: on the request's abort token a
        // reload mid-touch cancels a step's transaction in flight. It ends only with the host,
        // so a touch in progress never holds a shutdown.
        var stopping = services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping;

        // Only a per-tenant connection has a database of its own to bring up to the chain; a
        // shared one was migrated at startup like any install's.
        if (services.GetService<TenantMigrator>() is { } migrator)
        {
            await migrator.MigrateCurrent(stopping);
        }

        // And the shared one's own first touch: the schema is already there, what a new slug
        // has none of is rows.
        if (services.GetService<TenantBootstrap>() is { } bootstrap)
        {
            await bootstrap.TouchCurrent(stopping);
        }

        await next(context);
    }

    static bool Proven(string presented, string secret)
    {
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(secret));
    }

    static async Task<Tenant?> Resolve(string slug, TenantRoster? roster, CancellationToken cancellationToken)
    {
        if (TenantSlug.Normalize(slug) is not { } normalized)
        {
            return null;
        }

        var tenant = Tenant.For(normalized);

        // A site the proxy still routes here after its tenant moved away is the case this
        // refuses: planted, it would be a second, empty copy of a tenant that lives elsewhere.
        if (roster is { Declares: true } && !await roster.Holds(tenant, cancellationToken))
        {
            return null;
        }

        return tenant;
    }
}
