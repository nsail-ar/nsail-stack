// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using System.Text.Json;
using NSail.Harness.Pruning;

namespace NSail.Harness.GitHub;

// An organization's container packages on GitHub (ghcr.io), never its NuGet or npm ones, with the token
// Harness:Packages resolves at each call, so a rotated file is read where it stands.
public sealed class GitHubContainerPackages(IHttpClientFactory clients, HarnessOptions options) : IContainerPackages
{
    // Pages of a hundred: a package a push a day for years still reads whole, and one past it is refused, not cut.
    const int MaxPages = 100;

    public async Task<IReadOnlyList<string>> Names(string owner, CancellationToken ct = default)
    {
        var all = await Client().GetAll($"orgs/{Uri.EscapeDataString(owner)}/packages?package_type=container&per_page=100", maxPages: MaxPages, ct: ct);
        return all.Select(p => p.GetProperty("name").GetString()!).ToList();
    }

    public async Task<IReadOnlyList<ContainerVersion>> Versions(string owner, string package, CancellationToken ct = default)
    {
        var all = await Client().GetAll($"{PackagePath(owner, package)}/versions?per_page=100", maxPages: MaxPages, ct: ct);
        return all.Select(Version).ToList();
    }

    public async Task Delete(string owner, string package, long version, CancellationToken ct = default)
    {
        await Client().Send(HttpMethod.Delete, $"{PackagePath(owner, package)}/versions/{version}", ct: ct);
    }

    internal static ContainerVersion Version(JsonElement v)
    {
        var tags = v.TryGetProperty("metadata", out var metadata) && metadata.TryGetProperty("container", out var container)
            && container.TryGetProperty("tags", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(t => t.GetString()!).ToList()
                : [];
        return new ContainerVersion(v.GetProperty("id").GetInt64(), v.GetProperty("created_at").GetDateTimeOffset(), tags);
    }

    // A package's name may hold a `/`: it is one segment of the address.
    static string PackagePath(string owner, string package)
    {
        return $"orgs/{Uri.EscapeDataString(owner)}/packages/container/{Uri.EscapeDataString(package)}";
    }

    GitHubClient Client()
    {
        var token = Token() ?? throw new InvalidOperationException("Harness:Packages resolves no token");
        var http = clients.CreateClient(nameof(GitHubContainerPackages));
        GitHubClient.Configure(http, token.Value);
        return new GitHubClient(http, token) { Reread = Token };
    }

    GitHubToken? Token()
    {
        return options.Packages.ResolveToken() is { } value ? new GitHubToken(value, "Harness:Packages") : null;
    }
}
