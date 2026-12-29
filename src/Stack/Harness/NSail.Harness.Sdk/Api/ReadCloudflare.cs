// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

using NSail.Messaging;
using System.ComponentModel.DataAnnotations;

namespace NSail.Harness.Api;

// One call to Cloudflare's API through the harness's read-only token: GET alone, on a path its fixed list
// holds (zones and DNS records, Access apps and policies, tunnels, Workers logs). Path is the API's after
// `/client/v4`, with its query.
[HarnessAccess(HarnessAccess.Read)]
[Http(Post, "api/harness/read/cloudflare")]
public class ReadCloudflare : IMessage<CloudflareAnswer>
{
    [MaxLength(10)]
    public string Method { get; set; } = "GET";

    [MaxLength(500)]
    public required string Path { get; set; }
}

public sealed class CloudflareAnswer
{
    public int Status { get; init; }
    public required string Body { get; init; }
}
