// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness;

// The read-only Cloudflare API token the read door answers a seat's `cloudflare` calls with. It is a
// systemd credential of the harness's unit (its Credential name under CREDENTIALS_DIRECTORY), else a
// TokenFile; never a variable, so no lane and no seat inherits it. None: every call is refused.
public sealed class CloudflareOptions
{
    public const string DefaultCredential = "cloudflare-harness-read";

    public string Credential { get; set; } = DefaultCredential;
    public string? TokenFile { get; set; }
    public string Api { get; set; } = "https://api.cloudflare.com/client/v4";

    public string? ResolveToken()
    {
        var credentials = Environment.GetEnvironmentVariable("CREDENTIALS_DIRECTORY");
        var sealedFile = !string.IsNullOrWhiteSpace(credentials) && !string.IsNullOrWhiteSpace(Credential) ? Path.Combine(credentials, Credential) : null;
        foreach (var file in new[] { sealedFile, TokenFile })
        {
            if (!string.IsNullOrWhiteSpace(file) && File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } read) return read;
        }
        return null;
    }
}
