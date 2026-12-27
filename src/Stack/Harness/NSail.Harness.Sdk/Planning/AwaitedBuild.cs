// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// A product's test tenant that does not run the build its waiting walks need: the build it runs, or why it
// says none; the newest of the first releases holding each waiting story (null: no release holds any yet);
// since when the oldest of those was published; how many stories wait, and how many of them no release holds.
public sealed record AwaitedBuild(string Product, string Tenant, string? Runs, string? Why, string? Needs, DateTimeOffset? Since, int Stories, int Unreleased)
{
    // How long a tenant may lack a published build before the plan's note and the status page say since when.
    public static readonly TimeSpan Late = TimeSpan.FromDays(1);

    public bool IsLate(DateTimeOffset now)
    {
        return Since is { } at && now - at > Late;
    }
}
