// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Security.Cryptography;
using System.Text;
using NSail.Data;

namespace NSail.BaseServices.WebApi;

/// <summary>Where <c>Tenancy:ProxySecret</c> is set, a request that does not carry it in
/// <c>X-Proxy-Secret</c> is refused 403 before any tenant is resolved or created — static files
/// included, which skip every other tenancy step.</summary>
sealed class ProxySecretMiddleware : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        // Resolved per request rather than injected: this middleware is registered by every host
        // and installed by only some, and a constructor dependency on a service that a mode does
        // not register fails the container's own startup validation for hosts that never install it.
        if (context.RequestServices.GetService<TenancyOptions>()?.ProxySecret is { } secret
            && !string.IsNullOrWhiteSpace(secret)
            && !Proven(context.Request.Headers[TenancyMiddleware.ProxySecretHeader].ToString(), secret))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;

            return;
        }

        await next(context);
    }

    static bool Proven(string presented, string secret)
    {
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(secret));
    }
}
