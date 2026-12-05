// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace NSail.Harness.Jobs;

// A package pushed to a NuGet feed over its own protocol, from this process: the token rides a
// header of one request, never an argument another process lists or a line a log keeps. The feed's
// service index names where packages are published; a version the feed already holds is answered
// 409 and stands, so a cut taken up again pushes what is missing.
public sealed class NuGetFeed(HttpClient http, string index, string user, string token)
{
    const string PublishResource = "PackagePublish/2.0.0";

    string? _publish;
    bool _read;

    // Null when the feed holds the package; else what refused it.
    public async Task<string?> Push(string file, CancellationToken ct = default)
    {
        try
        {
            return await Send(file, ct);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or IOException || (e is TaskCanceledException && !ct.IsCancellationRequested))
        {
            // The client's timeout cancels the call as the caller's stop does; only the caller's is a stop.
            return $"{Path.GetFileName(file)} not pushed to {index}: {e.Message}";
        }
    }

    async Task<string?> Send(string file, CancellationToken ct)
    {
        if (!_read)
        {
            _publish = await PublishAddress(ct);
            _read = true;
        }
        if (_publish is not { } at) return $"{index} names no {PublishResource}";
        using var form = new MultipartFormDataContent();
        var package = new StreamContent(File.OpenRead(file));
        package.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(package, "package", Path.GetFileName(file));
        using var request = Authorized(HttpMethod.Put, at);
        request.Headers.Add("X-NuGet-ApiKey", token);
        request.Content = form;
        using var response = await http.SendAsync(request, ct);
        if (response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.Conflict) return null;
        return $"{Path.GetFileName(file)} refused by the feed: {(int)response.StatusCode} {Trim(await response.Content.ReadAsStringAsync(ct))}";
    }

    async Task<string?> PublishAddress(CancellationToken ct)
    {
        using var request = Authorized(HttpMethod.Get, index);
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return Publish(doc.RootElement);
    }

    // The publish address a service index names.
    internal static string? Publish(JsonElement index)
    {
        if (!index.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Array) return null;
        return resources.EnumerateArray()
            .FirstOrDefault(r => r.TryGetProperty("@type", out var type) && type.GetString() == PublishResource)
            is { ValueKind: JsonValueKind.Object } found && found.TryGetProperty("@id", out var id) ? id.GetString() : null;
    }

    HttpRequestMessage Authorized(HttpMethod method, string address)
    {
        var request = new HttpRequestMessage(method, address);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{user}:{token}")));
        return request;
    }

    static string Trim(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length > 300 ? line[..300] : line;
    }
}
