// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace NSail.Harness.Reading;

// Cloudflare's API as the read door reaches it: GET alone, on a fixed list of read endpoints — zones
// and DNS records, Access apps and policies, tunnels, Workers scripts and deployments — and nothing
// else, whatever the token itself might allow. A write is a story through the gate, never a seat's call.
public sealed partial class CloudflareReader(IHttpClientFactory clients, HarnessOptions options)
{
    public const string Client = "Cloudflare";

    const string Id = "[A-Za-z0-9_-]{1,64}";

    static readonly Regex[] Listed = new[]
    {
        "zones",
        $"zones/{Id}",
        $"zones/{Id}/dns_records",
        $"zones/{Id}/dns_records/{Id}",
        $"accounts/{Id}/access/apps",
        $"accounts/{Id}/access/apps/{Id}",
        $"accounts/{Id}/access/apps/{Id}/policies",
        $"accounts/{Id}/access/apps/{Id}/policies/{Id}",
        $"accounts/{Id}/access/policies",
        $"accounts/{Id}/access/policies/{Id}",
        $"accounts/{Id}/cfd_tunnel",
        $"accounts/{Id}/cfd_tunnel/{Id}",
        $"accounts/{Id}/cfd_tunnel/{Id}/connections",
        $"accounts/{Id}/cfd_tunnel/{Id}/configurations",
        $"accounts/{Id}/workers/scripts",
        $"accounts/{Id}/workers/scripts/{Id}/deployments",
        $"accounts/{Id}/workers/scripts/{Id}/tails",
    }.Select(p => new Regex($"^{p}$", RegexOptions.CultureInvariant)).ToArray();

    // Why a call is refused, none when the list holds it. A query is kept to plain parameters.
    public static string? Refused(string method, string path)
    {
        if (!string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase)) return $"{method} is not a read: the door takes GET alone";
        var (route, query) = path.Split('?', 2) is [var r, var q] ? (r, q) : (path, "");
        route = route.Trim('/');
        if (!Listed.Any(l => l.IsMatch(route))) return $"{route} is on no list the door reads";
        return query.Length == 0 || PlainQuery().IsMatch(query) ? null : "the query carries more than plain parameters";
    }

    public async Task<(int Status, string Body)> Get(string path, CancellationToken ct)
    {
        if (Refused("GET", path) is { } why) throw new InvalidOperationException(why);
        var token = options.Cloudflare.ResolveToken() ?? throw new InvalidOperationException($"no Cloudflare token on this machine (credential {options.Cloudflare.Credential})");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{options.Cloudflare.Api.TrimEnd('/')}/{path.TrimStart('/')}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await clients.CreateClient(Client).SendAsync(request, ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    [GeneratedRegex("^[A-Za-z0-9_.,:*=&-]{1,300}$")] private static partial Regex PlainQuery();
}
