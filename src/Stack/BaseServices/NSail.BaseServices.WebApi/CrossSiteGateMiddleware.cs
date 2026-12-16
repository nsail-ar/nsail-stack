// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using NSail.Problems;

namespace NSail.BaseServices.WebApi;

/// <summary>Refuses an unsafe request that a cookie authenticated and that another site sent.
/// <para>Tenants are sibling subdomains of one registrable domain, so <c>SameSite=Lax</c> sends
/// the session cookie with a form posted from any of them, and a command that takes no body
/// fires from a plain form. The browser says where a request came from: <c>Sec-Fetch-Site</c>,
/// and where it sends none, <c>Origin</c>. A request with neither is not a browser's (a server, a
/// webhook) and passes; so does one no cookie authenticated — anonymous or bearer — because
/// another site cannot borrow what the browser does not attach on its own.</para></summary>
public sealed class CrossSiteGateMiddleware : IMiddleware
{
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        if (IsUnsafe(context.Request.Method) && FromAnotherSite(context.Request) && await ByCookie(context).ConfigureAwait(false))
        {
            throw new BusinessException(SecurityProblem.Forbidden(context.Request.Path.HasValue ? context.Request.Path.Value! : "resource"));
        }

        await next(context);
    }

    static bool IsUnsafe(string method)
    {
        return HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);
    }

    static bool FromAnotherSite(HttpRequest request)
    {
        var sites = request.Headers["Sec-Fetch-Site"];

        // A browser writes it once; twice is no browser's answer and is nobody's own site.
        var site = sites.ToString();

        if (sites.Count > 1 || site.Contains(','))
        {
            return true;
        }

        if (site.Length > 0)
        {
            return site.Equals("same-site", StringComparison.OrdinalIgnoreCase)
                || site.Equals("cross-site", StringComparison.OrdinalIgnoreCase);
        }

        var origin = request.Headers.Origin.ToString();

        if (origin.Length == 0)
        {
            return false;
        }

        // "null" (a sandboxed frame, a redirect across origins) parses as no origin at all, and
        // is nobody's own.
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var from)
            || !Uri.TryCreate($"{request.Scheme}://{request.Host.Value}", UriKind.Absolute, out var own))
        {
            return true;
        }

        return Uri.Compare(from, own, UriComponents.SchemeAndServer, UriFormat.SafeUnescaped, StringComparison.OrdinalIgnoreCase) != 0;
    }

    // The scheme the ticket came from, not a header: a request may carry a cookie and an
    // Authorization header, and only the one that authenticated it says whether the browser
    // attached the credential on its own.
    static async Task<bool> ByCookie(HttpContext context)
    {
        if (context.Features.Get<IAuthenticateResultFeature>()?.AuthenticateResult is not { Succeeded: true, Ticket: { } ticket })
        {
            return false;
        }

        var schemes = context.RequestServices.GetRequiredService<IAuthenticationSchemeProvider>();
        var scheme = await schemes.GetSchemeAsync(ticket.AuthenticationScheme).ConfigureAwait(false);

        return scheme is not null && typeof(CookieAuthenticationHandler).IsAssignableFrom(scheme.HandlerType);
    }
}
