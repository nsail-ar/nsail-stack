// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace NSail.Harness.Jobs;

// The build a tenant serves, in its own words: the response header Live.Header on its Live.Url. A
// tenant that tells its build only to a signed-in caller is asked with a session the walker's own
// sign-in opens (Live.SignIn), so what is read is the deploy, never the cut.
internal static class TenantBuild
{
    // The value the tenant answered, or null and why it said none.
    public static async Task<(string? Build, string? Why)> Read(ProductOptions p, IReadOnlyDictionary<string, string> env, HttpMessageHandler? handler, CancellationToken ct)
    {
        var header = p.Live.Header ?? throw new InvalidOperationException($"{p.Name} names no Live.Header");
        using var http = handler is null ? new HttpClient(new HttpClientHandler { UseCookies = false, AllowAutoRedirect = false }) : new HttpClient(handler, disposeHandler: false);
        http.Timeout = TimeSpan.FromSeconds(10);
        try
        {
            var session = "";
            if (p.Live.SignIn is { Url: { Length: > 0 } door } signIn)
            {
                using var body = new StringContent(Fill(signIn.Body, Value(env, p.UserVariable), Value(env, p.PasswordVariable)), Encoding.UTF8, "application/json");
                using var signedIn = await http.PostAsync(door, body, ct);
                // A sign-in that redirects opens its session on the redirect: its cookies are read there, not where it points.
                if ((int)signedIn.StatusCode is < 200 or >= 400) return (null, $"its sign-in answered {(int)signedIn.StatusCode}");
                session = Cookies(signedIn.Headers);
                if (session.Length == 0) return (null, "its sign-in opened no session");
            }
            using var request = new HttpRequestMessage(HttpMethod.Get, p.Live.Url ?? p.Tenant);
            if (session.Length > 0) request.Headers.Add("Cookie", session);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var build = response.Headers.TryGetValues(header, out var values) ? values.FirstOrDefault() : null;
            return string.IsNullOrWhiteSpace(build) ? (null, $"its answer ({(int)response.StatusCode}) carries no {header}") : (build, null);
        }
        catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return (null, $"it did not answer ({e.Message})");
        }
    }

    // The sign-in's body with `{user}` and `{password}` as JSON string content.
    internal static string Fill(string body, string user, string password)
    {
        return body.Replace("{user}", JsonEncodedText.Encode(user).ToString(), StringComparison.Ordinal)
            .Replace("{password}", JsonEncodedText.Encode(password).ToString(), StringComparison.Ordinal);
    }

    // What a Cookie header sends back of an answer's Set-Cookie headers: each `name=value`.
    static string Cookies(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Set-Cookie", out var set)) return "";
        return string.Join("; ", set.Select(c => c.Split(';', 2)[0].Trim()).Where(c => c.Contains('=', StringComparison.Ordinal)));
    }

    static string Value(IReadOnlyDictionary<string, string> env, string? name)
    {
        return name is not null && env.TryGetValue(name, out var v) ? v : "";
    }
}
