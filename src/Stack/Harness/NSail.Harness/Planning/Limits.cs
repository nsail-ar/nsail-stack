// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Leonardo Porro and Emmanuel Arias. https://github.com/nsail-ar/nsail-stack

namespace NSail.Harness.Planning;

// What one machine may run at once, per resource. A Dev lane holds an Agent slot for
// its whole voyage and takes a Build slot only while it compiles (the build shim waits for
// one at every compiling dotnet, a run's or a watch's build included), so builds are rationed
// where they actually happen. Stories is the developer jobs past which no new story starts
// (HarnessOptions.StoriesPerTurn for each build turn); null bounds none.
public sealed record Limits(int Agents, int Builds, int Browsers, int? Stories = null)
{
    public int Of(Resource r)
    {
        return r switch
        {
            Resource.Agent => Agents,
            Resource.Build => Builds,
            Resource.Browser => Browsers,
            _ => 0,
        };
    }
}
