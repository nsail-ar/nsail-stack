// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSail.Harness.Locks;
using NSail.Harness.Rings;

namespace NSail.Harness.Tests;

// An Ops that keeps rings, behind the real client: the doors, states and refusals its documentation gives
// («The ring of a release»). An act stays filed until the test ends it (Land, Fail), and every ask that files one is
// written down, so a test counts what was asked twice.
sealed class RingOps : HttpMessageHandler, IHttpClientFactory
{
    public const string Token = "a-token-of-the-rings-ops";

    public sealed class Ring
    {
        public required string Version;
        public string Act = "Make";
        public string State = "Waiting";
        public string? Reason;
        public string Asked = "";
    }

    // By product and issue; a product's test ring under issue 0.
    public Dictionary<(string Product, int Issue), Ring> Rings { get; } = [];

    // Each act filed: `make shop/7 1.4.0-rc.1`, `update shop/7 ...`, `remove shop/7`, `update shop/test ...`.
    public List<string> Filed { get; } = [];

    // Every call, as method and path.
    public List<string> Calls { get; } = [];

    public HttpStatusCode? Down { get; set; }
    public bool Unreachable { get; set; }
    public string? Refuse { get; set; }

    // Whether this Ops gives a hotfix its ring beside the product's open release.
    public bool Hotfixes { get; set; }

    public static OpsOptions Options()
    {
        return new OpsOptions { Rings = new RingDoorOptions { Url = "https://ops.test/", Token = Token } };
    }

    public OpsRings Client(OpsOptions? options = null, ILogger<OpsRings>? log = null, TimeProvider? time = null)
    {
        return new OpsRings(options ?? Options(), this, log ?? NullLogger<OpsRings>.Instance, time);
    }

    public HttpClient CreateClient(string name)
    {
        return new HttpClient(this, disposeHandler: false);
    }

    public Ring Of(int issue, string product = "shop")
    {
        return Rings[(product, issue)];
    }

    // The box ends the open act: a removal leaves no ring.
    public void Land(int issue, string product = "shop", string state = "Done", string? reason = null)
    {
        var ring = Of(issue, product);
        if (ring is { Act: "Remove" } && state == "Done")
        {
            Rings.Remove((product, issue));
            return;
        }
        (ring.State, ring.Reason) = (state, reason);
        if (state == "Done") ring.Version = ring.Asked;
    }

    public void Fail(int issue, string reason, string product = "shop")
    {
        Land(issue, product, "Failed", reason);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        Calls.Add($"{request.Method} {path}");
        if (Unreachable) throw new HttpRequestException("no route to host");
        if (Down is { } down) return new HttpResponseMessage(down) { Content = new StringContent("<html>") };
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: Token }) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        var ask = request.Content is null ? default : JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries)[3..];
        string? Said(string name)
        {
            return ask.ValueKind == JsonValueKind.Object && ask.TryGetProperty(name, out var v) ? v.ToString() : null;
        }
        if (Refuse is { } rule && request.Method != HttpMethod.Get) return Refused(rule, $"refused by {rule}");
        return (request.Method.Method, parts) switch
        {
            ("POST", ["release-rings"]) => Make(Said("product")!, int.Parse(Said("issue")!, System.Globalization.CultureInfo.InvariantCulture), Said("version")!, Said("hotfix") == "True"),
            ("GET", ["release-rings", var p, var n]) => Stand(p, Number(n)),
            ("DELETE", ["release-rings", var p, var n]) => Remove(p, Number(n)),
            ("POST", ["release-rings", var p, var n, "update"]) => Update(p, Number(n), Said("version")!),
            ("POST", ["test-rings", var p, "update"]) => Update(p, 0, Said("version")!),
            ("GET", ["test-rings", var p]) => Stand(p, 0),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }

    static int Number(string n)
    {
        return int.Parse(n, System.Globalization.CultureInfo.InvariantCulture);
    }

    static string Name(string product, int issue)
    {
        return issue == 0 ? $"{product}/test" : $"{product}/{issue}";
    }

    HttpResponseMessage Make(string product, int issue, string version, bool hotfix)
    {
        if (!Rings.ContainsKey((product, issue)))
        {
            if (Rings.Keys.Where(r => r.Product == product && r.Issue is not 0).Select(r => (int?)r.Issue).FirstOrDefault() is { } living && !(hotfix && Hotfixes))
            {
                return Refused("ReleaseRingLives", $"{product} already has the ring of release {living}");
            }
            Rings[(product, issue)] = new Ring { Version = version, Asked = version };
            Filed.Add($"make {Name(product, issue)} {version}{(hotfix ? " hotfix" : "")}");
        }
        return Stand(product, issue);
    }

    HttpResponseMessage Update(string product, int issue, string version)
    {
        if (!Rings.TryGetValue((product, issue), out var ring)) return issue == 0 ? Refused("ProductHasNoTestRing", "") : Refused("ReleaseRingIsGone", "");
        if (ring is { Act: "Make", State: "Failed" }) return Refused("ReleaseRingWasNotMade", "");
        if (ring.Act == "Remove") return Refused("ReleaseRingIsLeaving", "");
        var open = ring.State is "Waiting" or "Running";
        if (ring is { Act: "Update" } && ring.Asked == version && ring.State != "Failed") return Stand(product, issue);
        if (open) return Refused("CellActInFlight", "");
        (ring.Act, ring.State, ring.Asked, ring.Reason) = ("Update", "Waiting", version, null);
        Filed.Add($"update {Name(product, issue)} {version}");
        return Stand(product, issue);
    }

    HttpResponseMessage Remove(string product, int issue)
    {
        if (Rings.TryGetValue((product, issue), out var ring) && !(ring.Act == "Remove" && ring.State != "Failed"))
        {
            if (ring.State is "Waiting" or "Running") return Refused("CellActInFlight", "");
            (ring.Act, ring.State, ring.Reason) = ("Remove", "Waiting", null);
            Filed.Add($"remove {Name(product, issue)}");
        }
        return Stand(product, issue);
    }

    HttpResponseMessage Stand(string product, int issue)
    {
        var ring = Rings.GetValueOrDefault((product, issue));
        var state = ring?.State ?? "Gone";
        return Json(state is "Waiting" or "Running" or "NoRecords" ? HttpStatusCode.Accepted : HttpStatusCode.OK, new
        {
            ring = Name(product, issue), address = ring is null || issue == 0 ? null : $"https://r{issue}.{product}.test", act = ring?.Act, state, version = ring?.Asked, reason = ring?.Reason,
        });
    }

    static HttpResponseMessage Refused(string code, string reason)
    {
        return Json(HttpStatusCode.Conflict, new { code, reason });
    }

    static HttpResponseMessage Json(HttpStatusCode status, object body)
    {
        return new HttpResponseMessage(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };
    }
}

// The fleet's locks in memory, a story's and a named one's, each its owner's to release. A test reads Held once what
// takes them stopped.
sealed class RingLocks : IStoryLock
{
    readonly Lock _gate = new();

    public Dictionary<string, LockHolder> Held { get; } = [];

    // The refusal of whatever is asked of the named ones, a story's apart.
    public Exception? NamedThrow { get; set; }

    // Called once the named lock was let go, before whoever let it go goes on.
    public Func<string, Task>? LetGo { get; set; }

    static string Name(int story)
    {
        return story.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public Task<bool> TryAcquire(int story, LockHolder holder, CancellationToken ct = default)
    {
        return TryAcquire(Name(story), holder, ct);
    }

    public Task<LockHolder?> Holder(int story, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult(Held.GetValueOrDefault(Name(story)));
    }

    public Task<bool> Release(int story, LockHolder owner, CancellationToken ct = default)
    {
        return Release(Name(story), owner, ct);
    }

    public Task<bool> Renew(int story, LockHolder owner, CancellationToken ct = default)
    {
        return Renew(Name(story), owner, ct);
    }

    public Task<IReadOnlyDictionary<int, LockHolder>> Holders(CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult<IReadOnlyDictionary<int, LockHolder>>(Held.Where(h => int.TryParse(h.Key, out _)).ToDictionary(h => int.Parse(h.Key, System.Globalization.CultureInfo.InvariantCulture), h => h.Value));
    }

    public Task<bool> TryAcquire(string name, LockHolder holder, CancellationToken ct = default)
    {
        if (NamedThrow is { } refused && !int.TryParse(name, out _)) return Task.FromException<bool>(refused);
        lock (_gate) return Task.FromResult(Held.TryAdd(name, holder));
    }

    public async Task<bool> Release(string name, LockHolder owner, CancellationToken ct = default)
    {
        bool gone;
        lock (_gate) gone = Held.TryGetValue(name, out var h) && h.Is(owner) && Held.Remove(name);
        if (gone && LetGo is { } told) await told(name);
        return gone;
    }

    public Task<bool> Renew(string name, LockHolder owner, CancellationToken ct = default)
    {
        lock (_gate) return Task.FromResult(Held.TryGetValue(name, out var h) && h.Is(owner));
    }

    public Task<IReadOnlyDictionary<string, LockHolder>> Named(CancellationToken ct = default)
    {
        if (NamedThrow is { } refused) return Task.FromException<IReadOnlyDictionary<string, LockHolder>>(refused);
        lock (_gate) return Task.FromResult<IReadOnlyDictionary<string, LockHolder>>(Held.Where(h => !int.TryParse(h.Key, out _)).ToDictionary());
    }
}

// A clock that moves when the test says so.
sealed class HandClock(DateTimeOffset? start = null) : TimeProvider
{
    DateTimeOffset _now = start ?? new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow()
    {
        return _now;
    }

    public void Advance(TimeSpan by)
    {
        _now += by;
    }
}
