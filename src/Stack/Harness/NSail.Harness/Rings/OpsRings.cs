// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NSail.Harness.Rings;

// The rings as Ops' doors keep them (Harness:Ops:Rings). A 202 or a 200 is where the act stands and a 409 the
// rule that refused it. Anything else — nobody answering, a 5xx, a 401, a page of something in front of Ops — is
// silence: the answer says why, and for Pause nothing more is asked of that ring. The others are asked all the same:
// one door that fails says nothing of the rest.
public sealed class OpsRings(OpsOptions options, IHttpClientFactory clients, ILogger<OpsRings> log, TimeProvider? time = null) : IRings
{
    const string Doors = "api/ops/node";

    internal static readonly TimeSpan Pause = TimeSpan.FromMinutes(2);

    // Ops answers an ask at once: the work is the box's.
    internal static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    internal const int ReasonChars = 2000;

    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    readonly TimeProvider _time = time ?? TimeProvider.System;
    readonly Lock _gate = new();
    readonly Dictionary<string, (DateTimeOffset Until, string Why)> _silent = [];
    bool _unknown;

    sealed record Ask(string? Product, int? Issue, string? Version, bool? Hotfix);

    sealed record Answered(string? Address, RingAct? Act, RingState? State, string? Version, string? Reason);

    sealed record Refusal(string? Code, string? Reason);

    public Task<RingAnswer> Read(string product, int release, CancellationToken ct = default)
    {
        return Send(HttpMethod.Get, $"release-rings/{Part(product)}/{release}", Name(product, release), null, ct);
    }

    public Task<RingAnswer> Make(string product, int release, string version, bool hotfix, CancellationToken ct = default)
    {
        return Send(HttpMethod.Post, "release-rings", Name(product, release), new Ask(product, release, version, hotfix ? true : null), ct);
    }

    public Task<RingAnswer> Update(string product, int release, string version, CancellationToken ct = default)
    {
        return Send(HttpMethod.Post, $"release-rings/{Part(product)}/{release}/update", Name(product, release), new Ask(null, null, version, null), ct);
    }

    public Task<RingAnswer> Remove(string product, int release, CancellationToken ct = default)
    {
        return Send(HttpMethod.Delete, $"release-rings/{Part(product)}/{release}", Name(product, release), null, ct);
    }

    public Task<RingAnswer> ReadTest(string product, CancellationToken ct = default)
    {
        return Send(HttpMethod.Get, $"test-rings/{Part(product)}", Name(product), null, ct);
    }

    public Task<RingAnswer> UpdateTest(string product, string version, CancellationToken ct = default)
    {
        return Send(HttpMethod.Post, $"test-rings/{Part(product)}/update", Name(product), new Ask(null, null, version, null), ct);
    }

    static string Part(string product)
    {
        return Uri.EscapeDataString(product);
    }

    // A ring among them all: a release's, or its product's test ring.
    static string Name(string product, int? release = null)
    {
        return $"{product}/{release}";
    }

    async Task<RingAnswer> Send(HttpMethod method, string door, string ring, Ask? ask, CancellationToken ct)
    {
        lock (_gate)
        {
            if (_silent.TryGetValue(ring, out var last) && _time.GetUtcNow() < last.Until) return Silence(last.Why);
        }
        var answer = await Asked(method, door, ask, ct);
        lock (_gate)
        {
            if (answer.Silent) _silent[ring] = (_time.GetUtcNow() + Pause, answer.Reason!);
            else _silent.Remove(ring);
        }
        return answer;
    }

    static RingAnswer Silence(string why)
    {
        return new RingAnswer(null, Reason: why);
    }

    async Task<RingAnswer> Asked(HttpMethod method, string door, Ask? ask, CancellationToken ct)
    {
        if (options.RingsUrl is not { } url) return Silence("no Harness:Ops:Rings names the Ops that makes the rings");
        if (options.ResolveRingsToken() is not { Length: > 0 } token) return Silence("the token of the Ops that makes the rings could not be read");
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Patience);
            using var request = new HttpRequestMessage(method, $"{url.TrimEnd('/')}/{Doors}/{door}");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            if (ask is not null) request.Content = JsonContent.Create(ask, options: Wire);
            using var answer = await clients.CreateClient(nameof(OpsRings)).SendAsync(request, limit.Token);
            if (answer.StatusCode == HttpStatusCode.Unauthorized)
            {
                lock (_gate)
                {
                    if (!_unknown) log.LogWarning("{Url} does not know the token its rings are asked with: no ring is made, updated nor removed until it does", url);
                    _unknown = true;
                }
                return Silence("Ops does not know the token its rings are asked with (401)");
            }
            lock (_gate) _unknown = false;
            var text = await answer.Content.ReadAsStringAsync(limit.Token);
            return answer.StatusCode switch
            {
                HttpStatusCode.OK or HttpStatusCode.Accepted when Of<Answered>(text) is { State: { } state } said => new RingAnswer(state, said.Act, said.Version, AddressOf(said.Address), Clean(said.Reason)),
                HttpStatusCode.Conflict when Of<Refusal>(text) is { Code: { Length: > 0 } code } refused => new RingAnswer(null, Reason: Clean(refused.Reason), Code: code),
                HttpStatusCode.BadRequest => new RingAnswer(null, Reason: "Ops read no ask in what was sent", Code: "BadRequest"),
                _ => Silence($"Ops answered {(int)answer.StatusCode}, and not as its rings' doors do"),
            };
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Silence(e is OperationCanceledException ? $"Ops did not answer in {Patience.TotalSeconds:0} s" : "Ops did not answer");
        }
    }

    // An absent field is one not said: Ops reads `hotfix` only where it is true.
    static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    static T? Of<T>(string text) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(text, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // The address goes on the issue in a marker, which a space or an angle bracket would end.
    static string? AddressOf(string? address)
    {
        return Uri.TryCreate(address, UriKind.Absolute, out var at) && at.Scheme is "https" or "http" ? at.GetLeftPart(UriPartial.Authority) : null;
    }

    static string? Clean(string? reason)
    {
        var said = Markers.StripStory(reason ?? "").Trim();
        return said.Length == 0 ? null : said.Length > ReasonChars ? $"{said[..ReasonChars]}…" : said;
    }
}
